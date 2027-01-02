# Pre-v2.0 Stabilization — Deep Code & Bug Audit Report (`docs/PRE_V2_AUDIT_REPORT.md`)

> **Status:** **PASS A COMPLETE (`365 / 365` files = 100% at `d92e355`; `40` findings: `AUD-001`–`AUD-040`) · PHASE 3 (BATCH B) COMPLETE (`B1` `506/506` + `B2` `522/522` + `B3` `539/539`) · PHASE 4 (BATCH C) COMPLETE (`539/539`) · PHASE 5 (BATCH D) COMPLETE (`543/543`) · PHASE 6 (BATCH E) COMPLETE (`547/547` × 2, `0` warnings, `0` errors; `AUD-025` `Fixed in E`; `AUD-005` FK schema deferred to `v3.0`).**  
> **Branch:** `stabilize/pre-v2.0-review` · **Baseline Commit:** `f8d9a239574be683bf8fda3b8a545b1d235e6021` · **Pass A Commit:** `d92e355` · **Locked Guardrails:** `22` immutable migrations (`0` `PendingModelChangesWarning`), `0` new NuGet packages.

---

## Section 1 — Top 10 Most Serious Findings (Final Ranked List After Pass A)

1. **`AUD-009` | `Critical` | `Fixed in B1` (`dc767f5`) | `BackupService.cs:1605-1721`, `SettingsService.cs:544-598`, `SettingsWindow.xaml.cs:367-397, 1938-1970`** — Full ZIP restore moves and permanently deletes `DataRootPath` (active DB, `settings.json`, `Backups/`, and safety ZIP) if `CustomAttachmentsFolder` overlaps it, and fails across volumes on drive roots.
2. **`AUD-001` | `High` | `Fixed in B1` (`7526970`) | `BackupService.cs:3047-3108`, `LegacyDataMigrationService.cs:427, 467`** — `SqliteConnection.BackupDatabase` runs without `busy_timeout`/retry plus 26 global `ClearAllPools()` calls, causing intermittent `SQLite Error 5: 'database is locked'` failures.
3. **`AUD-002` | `High` | `Fixed in B1` (`51b0771`) | `Sprint30CPerformanceOptimizationTests.cs:643-655`** — `Progress<ExportProgressInfo>` ThreadPool callbacks race with `using var cts` disposal, throwing unhandled `ObjectDisposedException` and crashing `testhost.exe` (verified safe in WPF progress dialogs).
4. **`AUD-010` | `High` | `Fixed in B1` (`489985a`) | `CaseService.cs:841-1006, 3437-3482`** — `UpdateCaseAsync` lacks a DB transaction and calls `ResolveOrCreateCustomerForCaseAsync` (`SaveChangesAsync`) mid-mutation, committing unversioned/unaudited partial `Case` edits and orphaned `Customer` rows on failure/conflict.
5. **`AUD-011` | `High` | `Fixed in B1` (`8eb4594`) | `CaseMeterFaultService.cs:48-68, 460-476`** — `MapToDto` calls `ComputeFaultDays` unguarded on read, crashing complaint fault loading with unhandled `ArgumentException` under workstation clock skew.
6. **`AUD-012` | `High` | `Fixed in B1` (`4f38346`, `7e8b374`) | `BackupService.cs:3065-3100, 2865-2995, 3707-3880`** — WAL-flagged `.db` backups spawn stray `.db-wal`/`.db-shm` sidecars in `Backups/` and falsely fail validation as "corrupted" on read-only network shares/USB media.
7. **`AUD-013` | `High` | `Fixed in B1` (`bae4305`) | `SettingsService.cs:111-399, 439-598`** — Omits `EnsureAdmin()` on settings export, skips `ValidateSettings()`/clamping/`SettingsChanged` on JSON import, and mutates singleton `_settings`/`_validationErrors` without thread locking.
8. **`AUD-030` | `Medium` | `Fixed in B3` (`b0e491d`) | `CaseDetailWindow.xaml.cs:2945-2954`, `MainWindow.xaml.cs:773-776, 841-868, 3448`** — `CaseDetailWindow.SaveButton_Click` sets `_bypassCloseGuard = true` and silently discards unsaved Tab 6 technical edits; `MainWindow` `Save`/`Ctrl+S` skips Tab 6 while reporting success; `Ctrl+Up/Down` ignores active filters.
9. **`AUD-014` | `Medium` | `Fixed in B2` (`ecdd14e`) | `SupportBundleService.cs:29-30, 153, 303-315, 465-481`** — `Pbkdf2HashRegex` misses actual `v1$PBKDF2-SHA256$600000$...` password hashes in logs, `VerifyBundleContainsZeroForbiddenEntries` omits `portable.mode`, and summary omits all 9 `v1.3`/`v2.0` tables.
10. **`AUD-018` | `Medium` | `Fixed in B2` (`b34cbfc`) | `WordTemplateService.cs:416-484`** — Non-atomic letter generation leaves orphaned files and allocates duplicate official yearly correspondence numbers (`YearlySequenceNumber`) on retry after step 3/4 failure.

### Final Audit Progress & 3-Tier Evidence Tally (Pass A Complete — 365 / 365 Files)

| Sub-Pass | Scope | Files | Status | Findings Logged |
| :---: | :--- | :---: | :---: | :--- |
| **A1** | Inventory & Baseline Checkpoint | 365 (manifest + baseline) | **Done** | 2 (`AUD-001`, `AUD-002`) |
| **A2-a** | Deep Audit — `Core` (`Data/`, `Models/`, `Migrations/`, `Assets/`, `.csproj`) | 87 | **Done** | 6 (`AUD-003`–`AUD-008`) |
| **A2-b** | Deep Audit — `Core/Services/` | 87 | **Done** | 17 (`AUD-009`–`AUD-025`, plus `AUD-001`/`AUD-005`/`AUD-006` expansions) |
| **A3-a** | Deep Audit — `WPF` Shell, Lifecycle, ViewModels, Services, Controls, Styles, Converters & Helpers | 64 | **Done** | 6 (`AUD-026`–`AUD-031`, plus `AUD-006`/`AUD-015`/`AUD-019`/`AUD-021`/`AUD-025` expansions) |
| **A3-b1** | Deep Audit — `WPF` 12 Heavy Operational Windows (`CaseDetail`, `Settings`, `Dashboard`, `AllCases`, `FlexibleReportBuilder`, `ExcelImport`, `MonthlyReport`, `MyWork`, `SubscriberProfile`, `Customers`, `AdvancedSearch`, `RecycleBin`) | 24 | **Done** | 5 (`AUD-032`–`AUD-036`, plus `AUD-006`/`AUD-009`/`AUD-015`/`AUD-021`/`AUD-029`/`AUD-030`/`AUD-031` expansions) |
| **A3-b2** | Deep Audit — `WPF` Remaining 25 Admin/Utility/Progress/Auth Windows & Dialogs | 50 | **Done** | 3 (`AUD-037`–`AUD-039`, plus `AUD-002`/`AUD-006`/`AUD-036` expansions) |
| **A4** | Deep Audit — `Tests` (`49`), `packaging/` (`2`), `scripts/` (`2`) + Mandatory Second Pass & Consolidation | 53 | **Done** | 1 (`AUD-040`, plus `AUD-001`/`AUD-002`/`AUD-006`/`AUD-016`/`AUD-026`/`AUD-031`/`AUD-038` expansions) |
| **Total** | **Full Repository (`100%` of source, test, packaging & script files)** | **365** | **Complete** | **40 (`AUD-001`–`AUD-040`)** |

| 3-Tier Evidence Label | Critical | High | Medium | Low | Total | Finding IDs |
| :--- | :---: | :---: | :---: | :---: | :---: | :--- |
| **`Reproduced`** | 0 | 2 | 0 | 0 | **2** | `AUD-001`, `AUD-002` |
| **`Confirmed by code reading`** | 1 | 4 | 26 | 4 | **35** | `AUD-003`–`AUD-006`, `AUD-009`–`AUD-023`, `AUD-025`–`AUD-040` |
| **`Potential (Latent)`** | 0 | 0 | 2 | 1 | **3** | `AUD-007`, `AUD-008`, `AUD-024` |
| **Total by Severity** | **1** | **6** | **28** | **5** | **40** | `AUD-001`–`AUD-040` |

- **Findings Requiring Separate DB Migration Approval:** `0` by default (`1` optional schema-hardening alternative on `AUD-005`) · **Requiring NuGet Approval:** `0`

---

## Section 2 — Complete Severity-Ranked Findings Register (`Critical` → `High` → `Medium` → `Low`)

> Existing IDs (`AUD-001`–`AUD-039`, plus new `AUD-040` from `A4`) are strictly preserved unchanged across all cross-references.

### 2.1 Critical Severity Findings

#### `AUD-009` — Catastrophic Data-Loss Hazard on Full ZIP Restore When `CustomAttachmentsFolder` Overlaps `DataRootPath` or Is Set to a Drive Root
- **ID:** `AUD-009`
- **Resolution Status:** **`Fixed in B1`** (`dc767f5` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Critical` · Likelihood: `Low` (requires Admin misconfiguring `CustomAttachmentsFolder` to the app data directory or a parent directory, then running Full ZIP Restore)
- **Dimension:** 2 (Data Integrity) & 10 (Environment & Deployment)
- **Location:** `CustomerIssuesManager.Core/Services/BackupService.cs:1605-1607, 1633-1636, 1656-1676, 1718-1721` (`BackupService.RestoreFullZipBackupAsync`), `CustomerIssuesManager.Core/Services/SettingsService.cs:544-598` (`SettingsService.ValidateSettings`), & UI path `CustomerIssuesManager/SettingsWindow.xaml.cs:367-397, 1938-1970` (`SelectCustomFolder_Click`, `SaveSettings_Click`)
- **Root Cause:** Neither `SettingsService.ValidateSettings()` nor `BackupService.RestoreFullZipBackupAsync` verifies that `CustomAttachmentsFolder` (`targetAttachmentsDir`) is an isolated directory disjoint from `DatabasePathResolver.DataRootPath`, the active `CustomerIssues.db` directory, `_backupDirectory`, `AppContext.BaseDirectory`, or a Windows drive root (`D:\`). During full ZIP restore, `RestoreFullZipBackupAsync` moves the entire `targetAttachmentsDir` directory tree to `previousAttachmentsRollbackDir`, replaces `targetAttachmentsDir` with extracted ZIP `attachments/`, runs post-restore migrations, and deletes `previousAttachmentsRollbackDir` recursively (`TryDeleteDirectoryQuietly` at `line 1720`).
- **Trigger Condition / Failure Scenario:**
  1. Admin sets **Custom Attachments Folder** to `%LocalAppData%\CustomerIssuesManager` (or Portable app root / parent of `CustomerIssues.db` and `Backups\`) and runs **Restore Full Backup (`.zip`)**.
  2. Line `1651` places the restored `CustomerIssues.db` into `DataRootPath`.
  3. Line `1660` executes `MoveDirectoryWithRetryAsync(targetAttachmentsDir, previousAttachmentsRollbackDir)`, moving the entire `DataRootPath` — **including the just-restored `CustomerIssues.db`, `settings.json`, `Logs\`, and `Backups\` (along with `safetyZipPath` created at `line 1617`)** — into `..\.attachments_rollback_<guid>`.
  4. Line `1683` runs post-restore EF Core `MigrateAsync` against `targetDbPath`, creating a **brand-new empty database** because `CustomerIssues.db` was moved away.
  5. Line `1720` runs `TryDeleteDirectoryQuietly(previousAttachmentsRollbackDir)`, **permanently deleting all historical backups, the pre-restore safety ZIP, `settings.json`, and the restored database**.
  6. Drive-root variant: If `CustomAttachmentsFolder` is `D:\`, `Path.GetDirectoryName(@"D:\")` returns `null`, `attachmentsParentDir` falls back to `targetDbDirectory` (`C:\...`), and `Directory.Move` fails across volumes.
- **Impact:** Irrecoverable loss of active database, `Backups/` (including the pre-restore safety backup), and `settings.json` on overlapping folder configuration; broken full ZIP restore on drive-root configuration.
- **Reproduction Steps:** In an isolated temp directory `T\DataRoot` containing `CustomerIssues.db` and `Backups\`, set `CustomAttachmentsFolder` to `T\DataRoot`, create a full `.zip` backup, and call `RestoreBackupAsync(zipPath)`; observe `T\DataRoot` moved into `T\.attachments_rollback_*`, replaced with an empty migrated DB + `attachments/`, and `T\.attachments_rollback_*` deleted at `line 1720`.
- **Proposed Fix:** Reject any `CustomAttachmentsFolder` that is a drive root (`Path.GetPathRoot(p) == p`) or overlaps/contains/equals `DataRootPath`, `Path.GetDirectoryName(activeDbPath)`, `BackupsDirectory`, or `AppBaseDirectory` in both `SettingsService.ValidateSettings` (and `SettingsWindow`) and as a hard pre-restore invariant inside `BackupService.RestoreFullZipBackupAsync`; also assert `previousAttachmentsRollbackDir` never contains `targetDbPath` or `_backupDirectory` before deletion. *(Zero DB/package changes required.)*

---

### 2.2 High Severity Findings

#### `AUD-001` — Intermittent `SQLite Error 5: 'database is locked'` in `BackupService.CreateSqliteBackupFileAsync` (+ Sibling `LegacyDataMigrationService` & Global `ClearAllPools()` Contention)
- **ID:** `AUD-001`
- **Resolution Status:** **`Fixed in B1`** (`7526970` · `2027-01-02`)
- **Label:** **`Reproduced`**
- **Severity & Likelihood:** Severity: `High` · Likelihood: `Medium`
- **Dimension:** 5 (Failure Modes) & 4 (Engineering & Architecture / Concurrency)
- **Location:** `CustomerIssuesManager.Core/Services/BackupService.cs:3047-3108` (`BackupService.CreateSqliteBackupFileAsync`, thrown at `line 3069`), `BackupService.cs:566, 978, 1086, 2806, 2993, 3145, 3878` (26 `SqliteConnection.ClearAllPools()` calls), & sibling `CustomerIssuesManager.Core/Services/LegacyDataMigrationService.cs:427, 467` (`CreateBackupAsync`)
- **Root Cause:**
  1. `sourceConnectionString` and `destinationConnectionString` open with `Pooling = false` and **no explicit `DefaultTimeout` / `PRAGMA busy_timeout`**, and `sourceConnection.BackupDatabase(destinationConnection)` (`sqlite3_backup_step(-1)`) executes with zero retry on transient `SQLITE_BUSY` (`5`) / `SQLITE_LOCKED` (`6`). (Identical unretried `BackupDatabase` pattern confirmed in `LegacyDataMigrationService.cs:427`.)
  2. `BackupService` invokes process-global `SqliteConnection.ClearAllPools()` 26 times — even immediately after disposing `Pooling = false` temporary connections that never enter any pool — forcibly evicting pooled connections across the entire process and triggering sudden last-connection WAL checkpoints on live databases.
- **Trigger Condition / Failure Scenario:** Any automatic startup/exit/manual/pre-import/pre-maintenance `.db` or `.zip` backup executed while another connection or WAL checkpoint briefly holds a SQLite lock on the database file.
- **Impact:** Spurious backup failures in production (blocking manual backup, Excel import, or maintenance) and flaky Release test runs (reproduced in Baseline Run 2).
- **Reproduction Steps:** Run `dotnet test CustomerIssuesManager.sln -c Release --no-build` repeatedly; observed failure in `Sprint28ABackupSafetyAndLockoutTests.AtomicDbBackup_FailureCleansUpTmpAndPreservesLastValidBackupIntact` (`Sprint28ABackupSafetyAndLockoutTests.cs:154-171`) with `Microsoft.Data.Sqlite.SqliteException : SQLite Error 5: 'database is locked'` at `BackupService.cs:3069`.
- **Proposed Fix:** Set `DefaultTimeout = 15` and `PRAGMA busy_timeout = 15000;` on backup connections, wrap `BackupDatabase` in a bounded exponential-backoff retry loop for transient `SqliteErrorCode is 5 or 6` (preserving immediate failure on `SQLITE_NOTADB = 26` and `.tmp` cleanup) in both `BackupService` and `LegacyDataMigrationService`, and remove unnecessary global `SqliteConnection.ClearAllPools()` calls after `Pooling = false` connections. *(Zero DB/package changes required.)*

---

#### `AUD-002` — Process Crash (`testhost.exe`) from `Progress<T>` ThreadPool Callback Racing with `CancellationTokenSource.Dispose()`
- **ID:** `AUD-002`
- **Resolution Status:** **`Fixed in B1`** (`51b0771` · `2027-01-02`)
- **Label:** **`Reproduced`**
- **Severity & Likelihood:** Severity: `High` · Likelihood: `Medium`
- **Dimension:** 4 (Engineering & Architecture / Concurrency) & 11 (Maintainability / Test Suite)
- **Location:** `CustomerIssuesManager.Core.Tests/Sprint30CPerformanceOptimizationTests.cs:643-655` (crash originates at `line 648`: `cts.Cancel();` inside `new Progress<ExportProgressInfo>(...)`)
- **Root Cause:** In xUnit (`SynchronizationContext.Current == null`), `System.Progress<T>.Report(...)` dispatches callbacks asynchronously via `ThreadPool.QueueUserWorkItem`. Multiple `ProcessedRows >= 250` progress reports queue concurrently; the first cancels `cts`, causing the export to throw `OperationCanceledException` and exit `using var cts` (disposing `cts`), while already-queued ThreadPool callbacks invoke `cts.Cancel()` on the disposed instance without synchronization or `catch (ObjectDisposedException)`.
- **Trigger Condition / Failure Scenario:** Rapid progress callbacks firing on ThreadPool threads while cancellation unwinds and disposes the owning `CancellationTokenSource`.
- **Impact:** Immediate unhandled-exception process crash aborting `testhost.exe` (reproduced in Baseline Run 3 at test 331). *(Production WPF progress dialogs — `ExportProgressDialog.xaml.cs:68-90`, `BackupProgressDialog.xaml.cs:68-86`, `AttachmentCopyProgressDialog.xaml.cs:69-87`, and `ExitBackupStatusWindow.xaml.cs:37-43` — were verified safe in `A3-b2`. Test-suite sweep in `A4` confirmed `Sprint26CustomersSearchAgingExportTests.cs:631` and `Sprint30BDailyUxAndMaintenanceTests.cs:415` already use synchronous progress helpers, and `Sprint32` uses pre-cancelled tokens only. Minor latent unlocked `List<T>.Add` inside `new Progress<T>` ThreadPool callbacks remains in `Sprint28ABackupSafetyAndLockoutTests.cs:330` and `Sprint30CPerformanceOptimizationTests.cs:521`.)*
- **Reproduction Steps:** Run `dotnet test CustomerIssuesManager.sln -c Release --no-build` repeatedly; `testhost.exe` aborts with unhandled `ObjectDisposedException` at `Sprint30CPerformanceOptimizationTests.cs:648`.
- **Proposed Fix:** Use a synchronous `IProgress<ExportProgressInfo>` helper or guard `cts.Cancel()` with `Interlocked.Exchange` + `catch (ObjectDisposedException)` in tests, and sweep all sibling `new Progress<` usages in `A3`/`A4`. *(Zero DB/package changes required.)*

---

#### `AUD-010` — Non-Transactional Partial Commit in `CaseService.UpdateCaseAsync` via `ResolveOrCreateCustomerForCaseAsync`
- **ID:** `AUD-010`
- **Resolution Status:** **`Fixed in B1`** (`489985a` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `High` · Likelihood: `Medium`
- **Dimension:** 2 (Data Integrity) & 4 (Engineering & Architecture)
- **Location:** `CustomerIssuesManager.Core/Services/CaseService.cs:841-903, 933-1006` (`CaseService.UpdateCaseAsync`) & `CaseService.cs:3437-3482` (`ResolveOrCreateCustomerForCaseAsync`)
- **Root Cause:** Unlike `CreateCaseAsync` and `DeleteCaseAsync`, `UpdateCaseAsync` does **not** open a database transaction (`BeginTransactionAsync()`). At `line 841` it loads `existing` (`Case`) as a **tracked** entity on `context`, mutates `existing.CustomerName`, `existing.Title`, and `existing.SubscriberNumber` (`lines 895-897`), and then calls `ResolveOrCreateCustomerForCaseAsync(context, ...)` (`line 898`). When the subscriber number is not yet in `Customers`, `ResolveOrCreateCustomerForCaseAsync` calls `await context.SaveChangesAsync()` (`line 3481`) on the **same `DbContext`**.
- **Trigger Condition / Failure Scenario:**
  1. Employee edits an existing complaint, enters/updates `SubscriberNumber` to a subscriber not yet present in `Customers`, and modifies other fields (`Status`, `Category`, `ProblemDescription`, etc.).
  2. At `line 3481`, `SaveChangesAsync()` immediately commits to SQLite **both** the new `Customer` row **and** the partial `Case` edits (`CustomerName`, `Title`, `SubscriberNumber`) — **before** `RowVersion` is incremented (`line 935`), before remaining fields/status transitions are applied, before `AuditLog` entries are added, and **outside** the `try/catch (DbUpdateConcurrencyException)` block (`lines 995-1006`).
  3. If a concurrent edit occurred before `line 3481`, raw `DbUpdateConcurrencyException` leaks instead of `CaseConcurrencyConflictException`. If a concurrency conflict or DB error occurs at `line 997`, partial unversioned/unaudited `Case` edits and an orphaned `Customer` remain permanently committed.
- **Impact:** Broken atomicity on complaint updates, potential unversioned/unaudited partial `Case` writes, orphaned `Customer` rows, and bypassed `CaseConcurrencyConflictException` translation.
- **Reproduction Steps:** Load an existing `Case` (`RowVersion = 1`), call `UpdateCaseAsync` with a brand-new `SubscriberNumber` while simulating a concurrent `RowVersion` bump or failure before `line 997`, and inspect `Cases` and `Customers` in SQLite.
- **Proposed Fix:** Wrap `UpdateCaseAsync` in `BeginTransactionAsync()` (with `TransactionRollbackHelper.RollbackSafelyAsync`), resolve/insert `Customer` before mutating tracked `existing` fields (or commit in one `SaveChangesAsync`), and translate `DbUpdateConcurrencyException` across the entire transaction. *(Zero DB/package changes required.)*

---

#### `AUD-011` — Unhandled `ArgumentException` Crash on Read in `CaseMeterFaultService.GetFaultsForCaseAsync` Under Clock Skew
- **ID:** `AUD-011`
- **Resolution Status:** **`Fixed in B1`** (`8eb4594` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `High` · Likelihood: `Medium`
- **Dimension:** 1 (Logic & Edge Cases) & 6 (Error Handling)
- **Location:** `CustomerIssuesManager.Core/Services/CaseMeterFaultService.cs:48-68, 460-476` (`GetFaultsForCaseAsync`, `MapToDto`) & `CustomerIssuesManager.Core/Services/CaseMeterFaultCalculator.cs:61-65` (`ComputeFaultDays`)
- **Root Cause:** `CaseMeterFaultCalculator.ComputeFaultDays` throws `ArgumentException` whenever effective end date `< start` (for ongoing faults where `meterReturnDate == null`, effective end date is `localToday.Date`). While `UpdateFaultAsync` (`line 342`), `SoftDeleteFaultAsync` (`line 417`), and `FlexibleExcelReportService.ComputeSafeFaultDays` (`line 868`) wrap `ComputeFaultDays` in a `try/catch` fallback returning `0` days, `CaseMeterFaultService.MapToDto` (`line 466`) calls `ComputeFaultDays` **unguarded** on every read.
- **Trigger Condition / Failure Scenario:** A complaint has an ongoing meter fault (`MeterReturnDate == null`, e.g., `FaultStartDate = 2027-01-02`), and the database/backup is opened on a PC whose system clock is behind (CMOS battery drift, manual clock adjustment, or timezone change to `2027-01-01`). Opening the complaint's Technical Details / Meter Faults tab calls `GetFaultsForCaseAsync`, throwing unhandled `ArgumentException`.
- **Impact:** Meter faults for the complaint fail to load in the UI until the workstation clock reaches `FaultStartDate`.
- **Reproduction Steps:** Insert an ongoing `CaseMeterFault` (`FaultStartDate = 2027-05-10`, `MeterReturnDate = null`), set `TimeProvider` to `2027-05-09`, and call `CaseMeterFaultService.GetFaultsForCaseAsync(caseId)` → throws `ArgumentException` at `CaseMeterFaultService.cs:466`.
- **Proposed Fix:** Clamp ongoing fault duration to `0` days in `CaseMeterFaultService.MapToDto` when `MeterReturnDate == null && today.Date < FaultStartDate.Date` (matching `FlexibleExcelReportService.ComputeSafeFaultDays`). *(Zero DB/package changes required.)*

---

#### `AUD-012` — WAL-Flagged `.db` Backups Spawn Stray `.db-wal`/`.db-shm` Sidecars in `Backups/` and Fail Validation on Read-Only Shares
- **ID:** `AUD-012`
- **Resolution Status:** **`Fixed in B1`** (`4f38346`, `7e8b374` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`** *(corroborated by `backup_*.db-wal`/`.db-shm` files observed in pre-flight read-only directory listing)*
- **Severity & Likelihood:** Severity: `High` · Likelihood: `Medium`
- **Dimension:** 5 (Failure Modes) & 10 (Environment & Deployment)
- **Location:** `CustomerIssuesManager.Core/Services/BackupService.cs:3065-3100` (`CreateSqliteBackupFileAsync`), `BackupService.cs:2865-2995` (`ValidateSqliteFileInternal`), `BackupService.cs:3707-3880` (`ReadDatabaseSequenceSnapshot`), & `BackupService.cs:2095-2115` (`InspectBackupArtifacts`)
- **Root Cause:** SQLite's `BackupDatabase` copies page 1 of the live WAL-mode database verbatim into `backup_*.db`, leaving SQLite header bytes `18` and `19` set to `2` (WAL mode) instead of switching the standalone backup file to `PRAGMA journal_mode=DELETE;`. Consequently, every `SqliteOpenMode.ReadOnly` connection opened against `backup_*.db` (including `CreateStartupBackupIfNeededAsync` at `line 221`, `ValidateBackupFileAsync`, and `InspectRestoreImpactAsync`) causes SQLite to create `backup_*.db-wal` and `backup_*.db-shm` next to the backup file — and throws `SqliteException` (`SQLITE_CANTOPEN` / `SQLITE_READONLY`) whenever the backup resides in a read-only folder.
- **Trigger Condition / Failure Scenario:**
  1. On every startup within the 6-hour skip window, `ValidateBackupFileAsync` creates permanent `.db-wal` and `.db-shm` files in `Backups/` (ignored by `InspectBackupArtifacts` because `parentDbPath` exists).
  2. Admin attempts to validate or restore a healthy `backup_*.db` located on a read-only network share (`\\Server\Backups\`) or write-protected USB drive: SQLite fails to create `-shm`, throws `SqliteException`, and `ValidateSqliteFileInternal` (`line 2979`) falsely rejects the healthy backup with `"ملف النسخة الاحتياطية تالف أو غير قابل للقراءة كقاعدة بيانات SQLite سليمة."`.
- **Impact:** Healthy `.db` backups cannot be restored directly from read-only shares/media; persistent `.db-wal`/`.db-shm` sidecar clutter in `Backups/`.
- **Reproduction Steps:** Create a `.db` backup from a WAL-mode database, place it in a read-only directory, and call `BackupService.ValidateBackupFileAsync(path)` → returns `IsValid = false` ("تالف").
- **Proposed Fix:** Execute `PRAGMA journal_mode=DELETE;` on the `.tmp` backup inside `CreateSqliteBackupFileAsync` before read-only verification and atomic rename; for existing legacy WAL-header `.db` backups, clean up transient sidecars on writable directories and fall back to validating a temp copy in `Path.GetTempPath()` if read-only open fails on a read-only directory. *(Zero DB/package changes required.)*

---

#### `AUD-013` — `SettingsService` Missing Admin Guard on Export, Unvalidated JSON Import Poisoning, and Thread-Unsafe `_settings` State
- **ID:** `AUD-013`
- **Resolution Status:** **`Fixed in B1`** (`bae4305` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `High` · Likelihood: `Medium`
- **Dimension:** 7 (Security) & 4 (Engineering & Architecture)
- **Location:** `CustomerIssuesManager.Core/Services/SettingsService.cs:111-399, 439-598` (`ExportSettingsAsync`, `GetSettingsAsJsonAsync`, `LoadSettingsFromJsonAsync`, `RecordBackupOutcome`, `ValidateSettings`)
- **Root Cause:**
  1. `ImportSettingsAsync` (`line 360`), `ResetToDefaults` (`line 322`), and `SaveSettings` (`line 111`) enforce `_currentUserSession?.EnsureAdmin()`, whereas `ExportSettingsAsync` (`line 343`) and `GetSettingsAsJsonAsync` (`line 375`) omit `EnsureAdmin()`.
  2. `LoadSettingsFromJsonAsync` (`line 380`) overwrites `_settings` and writes `settings.json` directly without calling `ValidateSettings()`, clamping out-of-range retention/window/font values, normalizing paths, or raising `SettingsChanged`.
  3. `_fileLock` only protects disk writes in `SaveSettingsInternal`; in-memory `_settings` properties and `_validationErrors` (`List<string>`) are read and mutated across UI threads and background startup/exit backup threads (`RecordBackupOutcome`) without synchronization.
- **Trigger Condition / Failure Scenario:** Importing a malformed/hand-edited settings JSON persists negative/out-of-range settings (`BackupCount = -99`, `FontSize = 999`, or overlapping paths) without firing `SettingsChanged`; concurrent `ValidateSettings()` and background `RecordBackupOutcome()` race on `_settings` and `List<string>` `_validationErrors`.
- **Impact:** RBAC asymmetry on settings export, unvalidated settings poisoning on JSON import, missed UI settings refresh, and thread-safety race on singleton state.
- **Reproduction Steps:** Call `LoadSettingsFromJsonAsync("{\"BackupCount\": -99, \"FontSize\": 999}")` → invalid values are persisted directly to disk and `SettingsChanged` never fires.
- **Proposed Fix:** Enforce `EnsureAdmin()` on `ExportSettingsAsync`, `GetSettingsAsJsonAsync`, and `LoadSettingsFromJsonAsync`; normalize, clamp, and validate deserialized `AppSettings` before committing and raise `SettingsChanged`; synchronize `_settings` and `_validationErrors` under a lock. *(Zero DB/package changes required.)*

---

### 2.3 Medium Severity Findings

#### `AUD-003` — `DatabasePathResolver.NormalizeDirectory` Corrupts Windows Drive-Root Paths (`E:\` → `E:`)
- **ID:** `AUD-003`
- **Resolution Status:** **`Fixed in B2`** (`d98aa89` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `Low–Medium`
- **Dimension:** 10 (Environment & Deployment)
- **Location:** `CustomerIssuesManager.Core/Data/DatabasePathResolver.cs:326-330` — `DatabasePathResolver.NormalizeDirectory(string directory)`
- **Root Cause:** `Path.GetFullPath(directory.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)` strips the mandatory root backslash from Windows drive roots (`"E:\\"` → `"E:"`), turning a root directory into a drive-relative path resolved against the process's per-drive current working directory.
- **Trigger Condition / Failure Scenario:** Portable Mode placed directly on a USB drive root (`E:\CustomerIssuesManager.exe` + `E:\portable.mode`) or `baseDirectory` set to `C:\`/`D:\`: `Path.Combine("E:", "portable.mode")` yields `"E:portable.mode"` (CWD-relative) instead of `E:\portable.mode`.
- **Impact:** Mis-detects `portable.mode` and resolves `CustomerIssues.db`, `Backups/`, `Attachments/`, `Logs/`, and `settings.json` to the wrong folder when rooted at a drive root.
- **Reproduction Steps:** Call `DatabasePathResolver.GetDefaultDatabasePath(@"C:\")` while `Environment.CurrentDirectory` is `C:\Projects\cust_c`; returns `C:\Projects\cust_c\CustomerIssues.db` instead of `C:\CustomerIssues.db`.
- **Proposed Fix:** In `NormalizeDirectory`, only trim trailing separators when `full.Length > (Path.GetPathRoot(full)?.Length ?? 0)` and guard `ToPortableRelativePathIfUnderBase` against double separators. *(Zero DB/package changes required.)*

---

#### `AUD-004` — `DatabasePathResolver.ResolveDatabasePath` Uses `Path.IsPathRooted` Instead of `Path.IsPathFullyQualified` and Strips Connection Options
- **ID:** `AUD-004`
- **Resolution Status:** **`Fixed in B2`** (`d98aa89` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `Low–Medium`
- **Dimension:** 10 (Environment & Deployment)
- **Location:** `CustomerIssuesManager.Core/Data/DatabasePathResolver.cs:247-311` (`ResolveDatabasePath`, `BuildConnectionString`)
- **Root Cause:** `ResolveDatabasePath` checks `Path.IsPathRooted(candidate)` instead of `Path.IsPathFullyQualified(candidate)` (unlike `ResolveBackupsDirectory` and `ResolveAttachmentsDirectory`), lacks `try/catch` guards on malformed path characters from `settings.json`, checks only `"Data Source="` (missing `"DataSource="`/`"Filename="`), and `BuildConnectionString` strips extra connection keywords / breaks `:memory:`.
- **Trigger Condition / Failure Scenario:** Configured path `"\CustomerIssues.db"` or `"C:custom.db"` escapes `DataRootPath`/Portable Mode to `C:\CustomerIssues.db` or CWD; invalid path characters in `settings.json` throw unhandled `ArgumentException`.
- **Impact:** Breaks Portable/AppData containment on partially rooted paths and crashes path resolution on malformed `settings.json` paths.
- **Reproduction Steps:** Call `DatabasePathResolver.ResolveDatabasePath(@"\CustomerIssues.db", @"D:\PortableApp")` → returns `C:\CustomerIssues.db` instead of `D:\PortableApp\CustomerIssues.db`.
- **Proposed Fix:** Use `Path.IsPathFullyQualified(candidate)` with leading-slash trimming and malformed-path exception guards across `DatabasePathResolver`, and preserve `:memory:` / connection aliases. *(Zero DB/package changes required.)*

---

#### `AUD-005` — Four Legacy EF Core Foreign Keys Default to `ON DELETE CASCADE` Instead of `RESTRICT`
- **ID:** `AUD-005`
- **Resolution Status:** **`Service-Guarded in B2` (`26e6ad5` · `2027-01-02`; Schema FK hardening deferred to `v3.0`)**
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `Low` *(A2-b verified that `EmployeeService.DeleteEmployeeAsync` only soft-deactivates `IsActive = false` and `CaseService.DeleteCategoryAsync` checks `IgnoreQueryFilters()` count == 0 before hard delete)*
- **Dimension:** 2 (Data Integrity / Schema Referential Integrity)
- **Location:** `CustomerIssuesManager.Core/Data/AppDbContext.cs:406-462`, `Migrations/20250720151844_InitialCreate.cs:95-194`, & `Migrations/AppDbContextModelSnapshot.cs:955-1208`
- **Root Cause:** Four required FKs (`Cases.CategoryId`, `AuditLogs.PerformedById`, `Correspondences.CreatedById`, `Attachments.UploadedById`) omitted explicit `.OnDelete(DeleteBehavior.Restrict)` in `OnModelCreating` and defaulted to `DeleteBehavior.Cascade` in SQLite.
- **Trigger Condition / Failure Scenario:** If any future code or raw maintenance operation hard-deletes an `Employee` who created `0` `Cases` (bypassing `Cases.CreatedById` `RESTRICT`) or hard-deletes an `IssueCategory` without service checks, SQLite silently cascade-deletes their `AuditLogs`, `Correspondences`, `Attachments`, or `Cases`.
- **Impact:** Latent schema-level cascade-deletion hazard if service-layer soft-delete guards were ever bypassed.
- **Reproduction Steps:** Inspect `AppDbContextModelSnapshot.cs:962, 983, 1007, 1192` — all four declare `.OnDelete(DeleteBehavior.Cascade)`.
- **Proposed Fix:** Keep and test strict service-layer hard-delete blocks in `EmployeeService` and `CaseService` *(Zero DB/package changes by default)*. *(Optional schema-level `Restrict` change `[REQUIRES SEPARATE DB MIGRATION APPROVAL — NOT DEFAULT]`.)*

---

#### `AUD-006` — `ADR-01` Formal Arabic, Colloquialisms, English Exceptions & Forbidden «قضية» / «مشكلة» / Record-«حالة» Strings Across `Core`
- **ID:** `AUD-006`
- **Resolution Status:** **`Fixed in B3`** (`e6ed5e5`, `e24cadf` · `2027-01-02`; legacy search/import synonyms retained; `packaging/installer.iss` left for Sprint 40)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `High`
- **Dimension:** 9 (Arabic Language & RTL / `ADR-01`)
- **Location:**
  - **Colloquial Egyptian Arabic in user-facing messages:** `IAuthService.cs:38` (`"الحساب ده لسه مالوش كلمة مرور..."`), `CaseConcurrencyConflictException.cs:11` (`"البيانات اتغيرت من نافذة أو جلسة تانية... اضغط «تحديث البيانات» علشان..."` — also names non-existent button `«تحديث البيانات»` instead of `«إعادة تحميل»`), `FileManagerService.cs:737` (`"الملف مش موجود في المسار المحفوظ. ممكن يكون اتمسح أو اتنقل..."`), `CustomerIssuesManager/AttachmentQuickActionHelper.cs:88, 108-109, 148, 181` (`"المرفق ده ملوش مسار..."`, `"مش قادرين نلاقي الملف"`), `CustomerIssuesManager/AttachmentDetailsWindow.xaml.cs:154, 175, 208, 239` (4 exact sibling alerts: `"المرفق ده ملوش مسار..."`, `"مش قادرين نلاقي الملف"`), `CustomerIssuesManager/SubscriberNumberInputHelper.cs:111-127` (`"مسجل قبل كده في ... حالة سابقة"`), `CustomerIssuesManager/SettingsWindow.xaml.cs:854, 990, 1004, 1916-1926` (`"حصل خطأ..."`, `"مش ملف قاعدة بيانات SQLite..."`, `"لازم يكون رقم صحيح"`), `CustomerIssuesManager/DashboardWindow.xaml.cs:1399, 1593` (`"مش جاهزة دلوقتي... مرة تانية"`), `CustomerIssuesManager/LoginWindow.xaml.cs:216, 242` (`"الحساب ده لسه مالوش كلمة مرور..."`), `CustomerIssuesManager/ChangePasswordDialog.xaml.cs:71` (`"ده أول تسجيل دخول للحساب ده."`), `CustomerIssuesManager/AuditLogWindow.xaml.cs:411` (`"حصل خطأ أثناء تصدير سجل التدقيق:"`), & `CustomerIssuesManager/PendingCorrespondencesWindow.xaml.cs:348` (`"المراسلة دي مش موجودة حالياً... ممكن تكون اتحذفت."`).
  - **Untranslated English exceptions:** `CaseExportService.cs:136` (`"Case not found"`), `CorrespondenceService.cs:297, 301` (`"Correspondence with ID ... not found"`, `"Employee with ID ... not found"`), `CaseService.cs:541, 545, 572, 750, 766, 770, 838, 1039, 1043`.
  - **Banned `«قضية»` / `«مشكلة»` / record-`«حالة»` & `yyyy-MM-dd` export dates:** `SearchCriteria.cs:37, 40-44` (`"عنوان القضية"`, `"تصنيف المشكلة"`), `CaseFilterHelper.cs:433, 444`, `BackupService.cs:1084` (`"قضية #{caseId}"` — caught in `A4` Second Pass), `CaseExportService.cs:59-82, 139-167, 360, 466, 643, 678-681, 727-770, 811` (sheet `"الحالات"`, `"عنوان القضية"`, `yyyy-MM-dd` in `FormatExportDate`), `StreamingExcelExporter.cs:115` (`"الحالات"`), `PdfReportService.cs:395-397, 425-432, 472-480, 567, 658, 784, 882-981, 1126, 1211` (`"تقرير تفصيلي لحالة عميل"`, `"عنوان القضية"`, `"المشاكل"`), `CustomerIssuesManager/Services/PrintService.cs:233, 250, 360, 396, 400, 404, 439, 442, 616, 675, 760, 1245` (`"تقرير تفصيلي لحالة عميل"`, `"عنوان القضية"`, `"المشاكل"`, `"توزيع عمر الحالات النشطة (Aging)"`, `"العنوان"`), `CustomerIssuesManager/PrintPreviewWindow.xaml.cs:33` (`"تقرير حالة العميل:"`), `RecycleBinService.cs:187, 191, 211, 491, 496, 535`, `AuditLogDiffHelper.cs:316` (`"رقم القضية"`), `FileManagerService.cs:759-795, 1168, 1252`, `CorrespondenceService.cs:148`, `CaseService.cs:682, 731, 847, 941, 1054, 1118-1323, 1605, 1957, 3326-3388`, & `CustomerIssuesManager/ManageCategoriesWindow.xaml.cs:188-190` (`"غير مرتبط بمشاكل"`, `"مرتبط بـ ... مشكلة"`). *(Non-bug Sprint 40 packaging note: `packaging/installer.iss:29` `AppNameArabic` still reads `"نظام إدارة مشاكل العملاء"` — decide during Sprint 40 whether to align or keep installed display name.)*
- **Root Cause:** Legacy `v1.0` strings and colloquial error drafts were never aligned to locked `ADR-01` (`AGENTS.md §7`: formal Arabic everywhere, `«شكوى / موضوع الشكوى / عنوان السكن»`, zero `«قضية»`, `«حالة»` strictly for workflow status, and `yyyy/MM/dd` dates).
- **Trigger Condition / Failure Scenario:** First-login without password, concurrent edit conflict, opening a missing attachment, exporting CSV/Excel/PDF/Text reports, or viewing Audit Log diffs.
- **Impact:** Direct `ADR-01` violations across user-facing dialogs and exported official reports, including a misleading concurrency button instruction (`«تحديث البيانات»`).
- **Reproduction Steps:** Trigger `CaseConcurrencyConflictException`, call `FileManagerService.OpenFile("missing.pdf")`, or export Single-Case PDF (`PdfReportService.GenerateSingleCaseReportAsync`).
- **Proposed Fix:** Standardize all user-facing messages, field labels, and export headers/date formats onto formal Arabic `ADR-01` terms (`yyyy/MM/dd`), while retaining backward-compatible legacy aliases in `CaseFilterHelper` and `ExcelCaseImportService`. *(Zero DB/package changes required.)*

---

#### `AUD-007` — Unsanitized Legacy `Cases.LastMeterReading` (`TEXT` → `decimal?`) Crashes EF Core Materialization on Non-Numeric Legacy Text
- **ID:** `AUD-007`
- **Resolution Status:** **`Fixed in B2`** (`8d61784` · `2027-01-02` · `0` pending model changes)
- **Label:** **`Potential (Latent)`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `Low`
- **Dimension:** 3 (Upgrades & Migrations)
- **Location:** `CustomerIssuesManager.Core/Models/Case.cs:109`, `Migrations/20250720151844_InitialCreate.cs:62`, & `Migrations/AppDbContextModelSnapshot.cs:186`
- **Root Cause:** Migration `#1` created `Cases.LastMeterReading` as `string` (`TEXT`); Migration `#3` remapped it to `decimal?` (`TEXT`) without sanitizing existing non-numeric strings. *(Note: A2-b verified zero SQL-side `OrderBy`/`Sum`/`Min`/`Max`/comparison queries run on `decimal` `TEXT` columns in EF Core services; all aggregations run in C# after materialization.)*
- **Trigger Condition / Failure Scenario:** Materializing a legacy `Case` row whose `LastMeterReading` contains `""`, `"غير متاح"`, `"120 م3"`, or Eastern Arabic digits `"١٢٠"` throws `System.FormatException` inside `SqliteDataReader.GetDecimal`.
- **Impact:** Blocks opening, editing, or exporting affected legacy rows.
- **Reproduction Steps:** Write `'غير متاح'` into `Cases.LastMeterReading` via raw SQLite and call `CaseService.GetCaseByIdAsync(id)` → throws `FormatException`.
- **Proposed Fix:** Configure a defensive `ValueConverter<decimal?, string?>` (or post-migration hygiene pass in `DatabaseMigrationService`) normalizing Arabic digits and falling back to `null` on non-numeric legacy text. *(Zero DB/package changes required.)*

---

#### `AUD-014` — Support Bundle Sanitizer Fails to Redact App PBKDF2 Password Hashes & Omits `portable.mode` / `v2.0` Table Counts
- **ID:** `AUD-014`
- **Resolution Status:** **`Fixed in B2`** (`ecdd14e` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `High`
- **Dimension:** 7 (Security) & 10 (Environment & Deployment)
- **Location:** `CustomerIssuesManager.Core/Services/SupportBundleService.cs:29-30, 153, 303-315, 465-481` vs `CustomerIssuesManager.Core/Services/Pbkdf2PasswordHasher.cs:14-15, 74-81`
- **Root Cause:** `Pbkdf2PasswordHasher` outputs `v1$PBKDF2-SHA256$600000$<salt>$<hash>`, whereas `SupportBundleSanitizer.Pbkdf2HashRegex` is `@"PBKDF2\$[^\s""',;\}\]]+"` (failing on `-SHA256$` and `v1$`); `VerifyBundleContainsZeroForbiddenEntries` omits `portable.mode`; `BuildDiagnosticsSummaryAsync` omits all 9 `v1.3`/`v2.0` tables; and fallback version at `line 153` hardcodes `"1.2.0"`.
- **Trigger Condition / Failure Scenario:** Generating a support bundle ZIP when logs contain a standalone `v1$PBKDF2-SHA256$...` token leaves the hash unredacted and exports incomplete `v2.0` table counts.
- **Impact:** Log-redaction regex bypass for actual app password hashes and stale diagnostic summary counts.
- **Reproduction Steps:** Call `SupportBundleSanitizer.SanitizeLogText("v1$PBKDF2-SHA256$600000$abc==$def==")` → hash is returned unredacted.
- **Proposed Fix:** Update `Pbkdf2HashRegex` to `@"(?:v\d+\$)?PBKDF2(?:-[A-Z0-9]+)?\$[^\s""',;\}\]]+"`, add `portable.mode` to `VerifyBundleContainsZeroForbiddenEntries`, add all 9 `v1.3`/`v2.0` tables to `BuildDiagnosticsSummaryAsync`, and update fallback version to `"2.0.0"`. *(Zero DB/package changes required.)*

---

#### `AUD-015` — Quick-Filter Chip «الشهر الحالي» Count Discrepancy (`CreatedDate` vs Effective `ReceivedDate ?? CreatedDate`)
- **ID:** `AUD-015`
- **Resolution Status:** **`Fixed in B2 (Core)` (`80fc403`, `779f495`) & `Fixed in B3 (WPF)` (`3865247` · `2027-01-02`)**
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `High`
- **Dimension:** 1 (Logic & Edge Cases)
- **Location:** `CustomerIssuesManager.Core/Services/CaseStatisticsService.cs:61-64` (`GetQuickFilterChipCountsAsync`), `CaseNumberHelper.cs:119-135` (`GetMonthGroupKey`), `CustomerIssuesManager/ViewModels/CaseListFilterViewModel.cs:538, 558` (`ComputeQuickFilterChipCounts*`), & sibling `CustomerIssuesManager/AllCasesWindow.xaml.cs:307-313` (`PopulateFilterOptions` `YearFilterComboBox`) vs `CaseFilterHelper.cs:256-268, 329-341` & `CaseStatisticsService.cs:117`
- **Root Cause:** `GetQuickFilterChipCountsAsync` counts `CurrentMonthCount` strictly by `c.CreatedDate >= monthStart && c.CreatedDate < nextMonthStart`, whereas `CaseFilterHelper` (when clicking the `«الشهر الحالي»` chip), `CaseStatisticsService.GetCaseStatisticsAsync` (`CasesThisMonth`), and `MonthlyManagementReportService` all use effective date `ReceivedDate` (when `>= 1901-01-01`) falling back to `CreatedDate`.
- **Trigger Condition / Failure Scenario:** Entering a backdated complaint or importing historical complaints via `ExcelCaseImportService` (`CreatedDate = today`, historical `ReceivedDate`) causes the `«الشهر الحالي»` chip badge to display a higher number than the actual rows shown when the chip is clicked (and higher than Dashboard `هذا الشهر`).
- **Impact:** Visible count mismatch on `MainWindow` / `AllCasesWindow` quick-filter chips.
- **Reproduction Steps:** Insert an active `Case` with `CreatedDate = 2027-01-02, ReceivedDate = 2026-11-15`: `GetQuickFilterChipCountsAsync().CurrentMonthCount` returns `1`, while `CaseFilterHelper.FilterCaseListItems(..., currentMonthOnly: true)` returns `0`.
- **Proposed Fix:** Align `GetQuickFilterChipCountsAsync`'s `CurrentMonthCount` query with the effective date predicate `(c.ReceivedDate != null && c.ReceivedDate >= minValidDate ? c.ReceivedDate : c.CreatedDate)`. *(Zero DB/package changes required.)*

---

#### `AUD-016` — Impossible to Unassign `PerformedByEmployeeId` in `CaseActionService.UpdateActionAsync` + Future-Date Edit Lockout on Legacy Actions
- **ID:** `AUD-016`
- **Resolution Status:** **`Fixed in B2`** (`47bb834` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `High`
- **Dimension:** 1 (Logic & Edge Cases)
- **Location:** `CustomerIssuesManager.Core/Services/CaseActionService.cs:235-254, 417-426` (`UpdateActionAsync`, `ValidateActionInput`), plus `A4` Second-Pass Core siblings `CustomerIssuesManager.Core/Services/CaseMeterFaultCalculator.cs:149, 164` & `CustomerIssuesManager.Core/Services/CaseTechnicalDetailsService.cs:105, 111, 964`
- **Root Cause:** `int? targetPerformerId = performedByEmployeeId ?? existing.PerformedByEmployeeId;` (`line 235`) coalesces `null` back to `existing.PerformedByEmployeeId` (making `else { performer = null; }` at `line 251` unreachable once assigned), and `ValidateActionInput` passes `originalStoredValue: null` on update (`line 421`). **`A4` Second Pass confirmed** the exact same missing `originalStoredValue` pattern on edit/upsert across Sprint 36–37 Core validators (`CaseMeterFaultCalculator.cs:149, 164` and `CaseTechnicalDetailsService.cs:105, 111, 964`) and their WPF panels (`AUD-031`), whereas `CaseService.cs:753, 762` and `CaseEditorViewModel.cs:409, 423` pass `originalStoredValue` properly.
- **Trigger Condition / Failure Scenario:** User edits a timeline action to clear the performing employee back to `"غير محدد"` (`null`) and saves: the previous employee remains assigned; or user edits notes on an action whose stored `ActionDate` appears ahead of a skewed workstation clock and gets blocked.
- **Impact:** Cannot clear a timeline action's performer once set; inconsistent date-tolerance behavior on updates.
- **Reproduction Steps:** Create a `CaseAction` with `performedByEmployeeId: 1`, then call `UpdateActionAsync(..., performedByEmployeeId: null)` → `PerformedByEmployeeId` remains `1`.
- **Proposed Fix:** Use `int? targetPerformerId = performedByEmployeeId;` directly in `UpdateActionAsync` and pass `originalStoredValue: existing.ActionDate` during update validation. *(Zero DB/package changes required.)*

---

#### `AUD-017` — `FlexibleReportFieldCatalog` Omits `Case.DebtAmount` & `FlexibleExcelReportService` Mishandles Sentinel `0001-01-01` `ReceivedDate` and Unbackfilled Search Rows
- **ID:** `AUD-017`
- **Resolution Status:** **`Fixed in B2`** (`00ba7f6` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `Medium`
- **Dimension:** 1 (Logic & Edge Cases)
- **Location:** `CustomerIssuesManager.Core/Services/FlexibleReportFieldCatalog.cs:104-166` & `CustomerIssuesManager.Core/Services/FlexibleExcelReportService.cs:458-475, 602-624` (`BuildFilteredCasesQuery`)
- **Root Cause:** (1) All 49 fields in `FlexibleReportFieldCatalog` omit `Case.DebtAmount` («مبلغ المديونية»). (2) `BuildFilteredCasesQuery` evaluates `(c.ReceivedDate ?? c.CreatedDate)` without guarding `c.ReceivedDate >= 1901-01-01`, so legacy rows storing `'0001-01-01'` in `ReceivedDate` fail `FromDate` filters and spuriously pass `ToDate` filters. (3) `SearchText` requires `c.NormalizedSearchText != null` and ignores `CaseSubscriberTransfers` previous/new customer names.
- **Trigger Condition / Failure Scenario:** User tries to include «مبلغ المديونية» in Flexible Report Builder (missing from catalog), or filters legacy complaints with `'0001-01-01'` `ReceivedDate` by date range.
- **Impact:** Missing debt column in Flexible Excel Reports and inaccurate date/text filtering on legacy or transfer records.
- **Reproduction Steps:** Inspect `FlexibleReportFieldCatalog.AllFields` (`0` entries for `DebtAmount`); run `PreviewReportAsync` with `FromDate = 2027-01-01` on a `Case` having `ReceivedDate = DateTime.MinValue, CreatedDate = 2027-01-01` → excluded.
- **Proposed Fix:** Add `DebtAmount` («مبلغ المديونية») to `FlexibleReportFieldCatalog`, guard `ReceivedDate >= MinValidDate` in `BuildFilteredCasesQuery`, and add `NormalizedSearchText == null` / subscriber-transfer search parity. *(Zero DB/package changes required.)*

---

#### `AUD-018` — Non-Atomic Letter Generation Pipeline in `WordTemplateService.GenerateLetterFromTemplateAsync` Leaves Orphaned Files and Creates Duplicate Correspondence Numbers on Retry
- **ID:** `AUD-018`
- **Resolution Status:** **`Fixed in B2`** (`b34cbfc` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `Medium`
- **Dimension:** 5 (Failure Modes) & 2 (Data Integrity)
- **Location:** `CustomerIssuesManager.Core/Services/WordTemplateService.cs:416-484` (`GenerateLetterFromTemplateAsync`)
- **Root Cause:** Writes output `.docx`, commits `AddCorrespondenceAsync` (allocating permanent `YearlySequenceNumber`), copies `.docx` to `Attachments/Case_{id}`, and commits `AddAttachmentAsync` sequentially with no cleanup of `copiedPath` if `AddAttachmentAsync` throws and no partial-completion result if step 3 or 4 fails after step 2 committed.
- **Trigger Condition / Failure Scenario:** `CopyFileToCaseFolder` or `AddAttachmentAsync` throws an I/O or transient SQLite error after `AddCorrespondenceAsync` already committed; the dialog reports failure and stays open, and clicking «توليد» again allocates a **second** duplicate `Correspondence` (`YearlySequenceNumber`) while leaving any copied file orphaned on disk.
- **Impact:** Duplicate official yearly correspondence numbers and orphaned attachment files on partial failure.
- **Reproduction Steps:** Inject an `IOException` / DB failure in `AddAttachmentAsync` after `AddCorrespondenceAsync` during `GenerateLetterFromTemplateAsync` with both checkboxes enabled.
- **Proposed Fix:** Roll back `copiedPath` if `AddAttachmentAsync` throws, and return a structured partial-warning `WordLetterGenerationResult` (with `RegisteredCorrespondence` populated and an attachment warning) whenever step 2 succeeded so the UI closes cleanly without duplicating the correspondence. *(Zero DB/package changes required.)*

---

#### `AUD-019` — Soft-Deleted Correspondences Leak into PDF, Word, and Dossier ZIP Reports When Passed In-Memory
- **ID:** `AUD-019`
- **Resolution Status:** **`Fixed in B2 (Core)` (`420ed7a`) & `Fixed in B3 (WPF)` (`762ef59` · `2027-01-02`)**
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `Medium`
- **Dimension:** 2 (Data Integrity)
- **Location:** `CustomerIssuesManager.Core/Services/PdfReportService.cs:368-371, 740-743`, `CustomerIssuesManager.Core/Services/WordExportService.cs:54-57`, `CustomerIssuesManager.Core/Services/CaseDossierExportService.cs:78-81`, & `CustomerIssuesManager/Services/PrintService.cs:446`
- **Root Cause:** Unlike `CaseExportService.GenerateCaseReportAsync` (`line 178`), none of these three report builders filters `.Where(c => !c.IsDeleted)` on in-memory `Correspondences`.
- **Trigger Condition / Failure Scenario:** Passing a `Case` or `IEnumerable<Correspondence>` loaded with `IgnoreQueryFilters()` or cached in memory prior to soft-deletion includes deleted Recycle Bin correspondences in generated PDF, Word, and Dossier ZIP outputs.
- **Impact:** Deleted correspondences rendered into official exported documents.
- **Reproduction Steps:** Pass a `Case` containing a `Correspondence` with `IsDeleted = true` to `PdfReportService.GenerateSingleCaseReportAsync` or `WordExportService.ExportSingleCaseToWordAsync` → deleted row is printed.
- **Proposed Fix:** Filter `.Where(c => c != null && !c.IsDeleted)` defensively in `PdfReportService`, `WordExportService`, and `CaseDossierExportService`. *(Zero DB/package changes required.)*

---

#### `AUD-020` — Excel KPI Summary `COUNTIF` Miscounts Category or Employee Labels Containing Wildcards (`*`, `?`, `~`) or Relational Operators (`<`, `>`)
- **ID:** `AUD-020`
- **Resolution Status:** **`Fixed in B2`** (`f1fed40` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `Medium`
- **Dimension:** 1 (Logic & Edge Cases)
- **Location:** `CustomerIssuesManager.Core/Services/CaseExportService.cs:1022-1035, 1058-1070` (`BuildKpiSummarySheet`) & `CustomerIssuesManager.Core/Services/StreamingExcelExporter.cs:784-789, 811-816` (`WriteKpiSummaryWorksheet`)
- **Root Cause:** Both KPI exporters switch from `COUNTIF(range, A{r})` to exact `SUMPRODUCT(--(range=A{r}))` only when `StartsWithFormulaTrigger` is true, overlooking Excel `COUNTIF` wildcard/operator evaluation on `*`, `?`, `~`, `<`, and `>`.
- **Trigger Condition / Failure Scenario:** Exporting a workbook when a category or employee name contains `*`, `?`, or leading `<`/`>` causes Excel's `COUNTIF` on Sheet 1 to match unintended rows and display wrong totals/percentages > 100%.
- **Impact:** Corrupted KPI summary counts in management Excel exports for names containing Excel metacharacters.
- **Reproduction Steps:** Export 2 categories (`"عدادات *"` with 1 case, `"عدادات منزلية"` with 4 cases) via `ExportCasesWorkbookWithKpiAsync` and evaluate Sheet 1 formulas → `"عدادات *"` counts all `5` cases.
- **Proposed Fix:** Use exact equality `SUMPRODUCT(--(range=A{r}))` unconditionally (or whenever label contains `*`, `?`, `~`, `<`, `>`, `=`) in both `CaseExportService` and `StreamingExcelExporter`. *(Zero DB/package changes required.)*

---

#### `AUD-021` — Aging Summary Tables in Excel and PDF Omit `ActiveCasesUnknownAge`, Causing Bucket-to-Total Mismatch
- **ID:** `AUD-021`
- **Resolution Status:** **`Fixed in B2 (Core)` (`f1fed40`) & `Fixed in B3 (WPF)` (`3865247` · `2027-01-02`)**
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `Medium`
- **Dimension:** 1 (Logic & Edge Cases)
- **Location:** `CustomerIssuesManager.Core/Services/CaseExportService.cs:744-763` (`ExportAgingReportToExcelAsync`), `CustomerIssuesManager.Core/Services/PdfReportService.cs:967-998` (`BuildStatisticsDocument`), `CustomerIssuesManager/Services/PrintService.cs:760-767` (`BuildStatisticsReportDocument`), & `CustomerIssuesManager/DashboardWindow.xaml:407-447` / `DashboardWindow.xaml.cs:297-300` (Aging cards)
- **Root Cause:** Both outputs render only the 4 dated aging buckets (`UnderOneYear`..`OverFiveYears`) and omit `statistics.ActiveCasesUnknownAge`, while displaying `statistics.ActiveCases` (`100.0%`) as the total/denominator; `ExportAgingReportToExcelAsync` also uses caller-supplied `statistics` on Sheet 1 rather than aggregating `snapshotActiveCases` written to Sheet 2.
- **Trigger Condition / Failure Scenario:** Exporting Aging Excel or Statistics PDF on a database with 1+ active legacy complaint lacking valid dates (`> 1900`): bucket counts sum to less than the Total row.
- **Impact:** Inconsistent management report totals on legacy datasets.
- **Reproduction Steps:** Seed 1 active `Case` with `CreatedDate = null, ReceivedDate = null` and 1 active `Case` dated today, then export Aging Excel and Statistics PDF → buckets sum to `1` (`50.0%`) while Total shows `2` (`100.0%`).
- **Proposed Fix:** Render an explicit `"غير محدد التاريخ"` row when `ActiveCasesUnknownAge > 0` in both services, and compute Sheet 1 counts in `ExportAgingReportToExcelAsync` directly from `snapshotActiveCases`. *(Zero DB/package changes required.)*

---

#### `AUD-022` — Unversioned `Case.CustomerId` Mutations Allow Stale Open Complaint Editors to Resurrect Deleted `Customer` Records (+ Unsynchronized Unique Check)
- **ID:** `AUD-022`
- **Resolution Status:** **`Fixed in B2`** (`225178d` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `Medium`
- **Dimension:** 2 (Data Integrity) & 4 (Engineering & Architecture)
- **Location:** `CustomerIssuesManager.Core/Services/CaseService.cs:3613-3661` (`CreateCustomerAsync`), `CaseService.cs:3717-3766` (`UpdateCustomerAsync`), `CaseService.cs:3802-3810` (`DeleteCustomerAsync`), & `CustomerIssuesManager.Core/Data/AppDbContext.cs:31-70`
- **Root Cause:** `CreateCustomerAsync` and `DeleteCustomerAsync` mutate `Case.CustomerId` without incrementing `Case.RowVersion += 1`; `CreateCustomerAsync`/`UpdateCustomerAsync` check unique `NormalizedSubscriberNumber` without a per-DB lock or `DbUpdateException` translation; and `UpdateCustomerAsync` does not auto-link unlinked `Cases` matching an updated subscriber number.
- **Trigger Condition / Failure Scenario:** Admin deletes a `Customer` in `CustomersWindow` (`Case.CustomerId` becomes `null`, `RowVersion` stays `1`) while that complaint (`RowVersion = 1`) is open in `MainWindow` or `CaseDetailWindow`; saving the open complaint passes `RowVersion` check and silently re-creates the deleted `Customer`.
- **Impact:** Stale open editors resurrect deleted `Customer` records without concurrency detection; concurrent customer creation throws raw `DbUpdateException`.
- **Reproduction Steps:** Load `Case` #1 (`RowVersion = 1`), call `DeleteCustomerAsync(customerId)`, then call `UpdateCaseAsync` with the pre-loaded `Case` #1 → save succeeds and re-inserts the deleted `Customer`.
- **Proposed Fix:** Increment `c.RowVersion += 1` whenever `Case.CustomerId` is modified, guard customer create/update with a per-DB lock + unique-constraint `DbUpdateException` translation, and auto-link matching unlinked cases in `UpdateCustomerAsync`. *(Zero DB/package changes required.)*

---

#### `AUD-023` — Core Validation, Search Parity, and Audit-Actor Attribution Gaps (`CaseService`, `CorrespondenceService`, `EmployeeService`, `CaseAuditSerializer`)
- **ID:** `AUD-023`
- **Resolution Status:** **`Fixed in B2`** (`c566b08` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `Medium`
- **Dimension:** 1 (Logic & Edge Cases), 7 (Security / Audit), & 9 (Search Parity)
- **Location:**
  - `CustomerIssuesManager.Core/Services/CaseService.cs:262-427, 479-575, 736-845, 2402-2494, 2777-2850`
  - `CustomerIssuesManager.Core/Services/CorrespondenceService.cs:78-108, 326-350`
  - `CustomerIssuesManager.Core/Services/EmployeeService.cs:186-200, 256-270`
  - `CustomerIssuesManager.Core/Services/CaseAuditSerializer.cs:125-185`
- **Root Cause:**
  1. **Validation gaps:** `CaseService` rejects inactive `BusinessActivity`/`MeterCode` on create/change, but does **not** reject inactive `IssueCategory` or inactive `ResponsibleEmployee`, whitespace-only `CustomerName`, or negative `DebtAmount`/`LastMeterReading`; `CorrespondenceService` lacks future-date checks on `SentDate`/`DateReceived`/`ResponseDate` and allows blank `MessageContent` on create; `EmployeeService` lacks blank `Name` validation and `AdminGuardLock` on create.
  2. **Search parity gaps:** `ProjectCaseListItemsAsync` returns early at `line 332` when `includeSummaryDetails == true` (skipping `NormalizedSearchText == null` fallback backfill); `SearchCasesAsync` omits `normalizedMeterToken`/`MatchesMeterNumberPreNormalized`; `SearchCasesComprehensiveAsync` (`Comprehensive`) omits `Category.CategoryName` and `Status`.
  3. **Audit actor precedence:** `CaseAuditSerializer.ResolveAuditActorAsync` evaluates caller-supplied `preferredActorId` before `_currentUserSession.CurrentUserId` and silently attributes unauthenticated/system events to the lowest-ID active `Admin` without marking `"النظام"`.
- **Trigger Condition / Failure Scenario:** Stale open window assigns a just-deactivated category/employee; searching `"MTR-1234"` against `"MTR 1234"` via `SearchCasesAsync` or searching a category name in «بحث شامل» misses valid complaints; background/system audit entries record a human Admin's personal name.
- **Impact:** Inconsistent domain validation between Core and UI, divergent search results across entry points, and ambiguous system audit attribution.
- **Reproduction Steps:** Create a `Case` with `MeterNumber = "MTR 1234"` and `Category = "عطل عداد"`: `SearchCasesAsync("MTR-1234")` returns `0` rows, and `SearchCasesComprehensiveAsync` (`Comprehensive`, `"عطل عداد"`) returns `0` rows.
- **Proposed Fix:** Enforce Core validation invariants (preserving unchanged legacy assignments on `UpdateCaseAsync`), unify search predicates and unbackfilled projection backfill across `CaseService`, and prioritize session actor / label automated fallback in `ResolveAuditActorAsync`. *(Zero DB/package changes required.)*

---

#### `AUD-024` — Non-Atomic File Overwrite & Partial-Batch File Orphaning in Attachment Migration and Audit CSV Export
- **ID:** `AUD-024`
- **Resolution Status:** **`Fixed in B2`** (`352d9f3` · `2027-01-02`)
- **Label:** **`Potential (Latent)`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `Low`
- **Dimension:** 5 (Failure Modes) & 2 (Data Integrity)
- **Location:**
  - `CustomerIssuesManager.Core/Services/FileManagerService.cs:598-700` (`MigrateManagedAttachmentsDirectoryAsync`)
  - `CustomerIssuesManager.Core/Services/CaseService.cs:3325-3416` (`MigrateLinkedAttachmentsAsync`)
  - `CustomerIssuesManager.Core/Services/AuditLogDiffHelper.cs:586-605` (`ExportAuditLogsToCsvAsync`)
- **Root Cause:**
  1. `MigrateManagedAttachmentsDirectoryAsync` does not block `newBasePath` from being nested inside `previousBasePath` (e.g., `Attachments\Case_Archive` matches `Case_*` wildcard during enumeration) and copies directly via `File.Copy(srcFile, destFile)` without `.tmp` + atomic `File.Move`, so a truncated file left by disk-full is permanently skipped on retry (`if (File.Exists(destFile)) SkippedExistingCount++`).
  2. `MigrateLinkedAttachmentsAsync` copies all linked files across disk before a single end-of-method `SaveChangesAsync` (`line 3412`), leaving orphaned files on cancellation/DB error.
  3. `AuditLogDiffHelper.ExportAuditLogsToCsvAsync` opens `new StreamWriter(filePath, append: false)` directly instead of `.tmp` + atomic `File.Move`.
- **Trigger Condition / Failure Scenario:** Disk-full, I/O interruption, or user cancellation midway through attachment folder migration, linked-attachments migration, or Audit Log CSV overwrite.
- **Impact:** Truncated/skipped migrated attachment, orphaned duplicate copies, or corrupted overwritten Audit Log CSV.
- **Reproduction Steps:** Inspect `FileManagerService.cs:628-658`, `CaseService.cs:3370-3412`, and `AuditLogDiffHelper.cs:592`.
- **Proposed Fix:** Reject nested source/destination folders and use `.tmp` + atomic `File.Move` in `MigrateManagedAttachmentsDirectoryAsync` and `ExportAuditLogsToCsvAsync`; commit per-file (or roll back copied files on cancellation/error) in `MigrateLinkedAttachmentsAsync`. *(Zero DB/package changes required.)*

---

#### `AUD-025` — Cross-Channel `v2.0` Field Parity Gap Across Non-Flexible Export, Summary, Template & Import Services
- **ID:** `AUD-025`
- **Resolution Status:** **`Fixed in E`** (`408480e`, `93a0cda`, `6bd576b`, `2706632`, `5be7bbd`, `f2ed6a3` · `2027-01-02` · `547/547` Release tests × 2, `OpenXmlValidator == 0`, OWASP 6-trigger verified)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `High`
- **Dimension:** 1 (Logic & Edge Cases) & 11 (Maintainability / Output Consistency)
- **Location:** `WordExportService.cs`, `WordTemplateService.cs`, `CaseDossierExportService.cs`, `PdfReportService.cs`, `ComplaintSummaryFormatter.cs`, `CaseExportService.cs`, `StreamingExcelExporter.cs`, `ExcelCaseImportService.cs`, `CustomerIssuesManager/Services/PrintService.cs:350-445`, & `CaseService.GetCaseByIdAsync` (`CaseService.cs:430-455`)
- **Root Cause:** Outside Sprint 38's `FlexibleExcelReportService`, existing single-case and list output/summary/template/import services still render only `v1.x` fields and do not load or format Sprint 35–37 `SubscriberType`, `BusinessActivity`, `MeterNumber`, `MeterCode`, `CaseMeterFaults`, `CaseMeterReadingError`, `CaseMeterTampering`, `CaseSubscriberTransfer`, or Sprint 31 `CaseActions`.
- **Trigger Condition / Failure Scenario:** Exporting Single-Case Word (`.docx`), 1-Click Complaint Dossier (`.zip`), Single-Case PDF, Word Template letter, or Quick Summary copy on a complaint with populated `v2.0` meter/technical data omits all `v2.0` fields and technical sections.
- **Impact:** Official single-complaint outputs and summaries omit `v2.0` technical details recorded in the UI *(feeds Phase 6 / Batch E Outputs, Print, Export & Reports Review)*.
- **Reproduction Steps:** Populate `SubscriberType`, `MeterNumber`, and `CaseMeterFaults` on a complaint and export via `WordExportService.ExportSingleCaseToWordAsync` or `ComplaintSummaryFormatter.FormatSummary` → `v2.0` fields are absent.
- **Proposed Fix:** Enrich Single-Case Word, Dossier ZIP, Print/PDF, Quick Summary, and Word Template placeholders with populated `v2.0` subscriber/meter fields and active technical sections during Phase 6 (Batch E). *(Zero DB/package changes required.)*

---

#### `AUD-026` — `AuthService.ClearLoginLockout` Lacks Admin RBAC Guard, Audit Logging, and Uses Deadlock-Prone Sync-Over-Async
- **ID:** `AUD-026`
- **Resolution Status:** **`Fixed in B2`** (`375929c` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`** *(missing `EnsureAdmin()` & missing `AuditLog` confirmed; WPF UI-thread deadlock sub-aspect is latent with `0` callers across the entire solution — `Core`, `WPF`, and `Tests`)*
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `Low` *(currently uncalled by WPF UI; exposed on public `IAuthService` contract)*
- **Dimension:** 3 (Security & RBAC), 2 (Data Integrity / Audit Trail), & 4 (Engineering & Architecture / Concurrency)
- **Location:** `CustomerIssuesManager.Core/Services/AuthService.cs:103-148` (`ClearLoginLockout`, `ClearLoginLockoutInternalAsync`) & `CustomerIssuesManager.Core/Services/IAuthService.cs:98`
- **Root Cause:**
  1. Unlike `AdminUnlockEmployeeAsync`, `ClearLoginLockout(int employeeId)` does **not** call `_currentUserSession?.EnsureAdmin()`, allowing any caller with `IAuthService` to reset lockout counters (`FailedLoginAttempts = 0`, `LockoutEndUtc = null`) regardless of role or authentication state.
  2. It writes **zero** `AuditLog` record when clearing a lockout, leaving security-relevant lockout resets invisible in the audit trail.
  3. It blocks synchronously via `ClearLoginLockoutInternalAsync(employeeId).GetAwaiter().GetResult()` while its internal `await` calls (`AdminGuardLock.AcquireAsync`, `DbContextLease.AcquireAsync`, `BeginTransactionAsync`, `FirstOrDefaultAsync`, `SaveChangesAsync`, `CommitAsync`) omit `.ConfigureAwait(false)`, which deadlocks if invoked on a thread with a `SynchronizationContext` (such as the WPF Dispatcher thread).
- **Trigger Condition / Failure Scenario:** Any future WPF or service caller invoking `IAuthService.ClearLoginLockout(id)` bypasses RBAC and audit logging, and freezes the WPF UI thread permanently via sync-over-async deadlock. *(Recursive scan of `CustomerIssuesManager/**/*.{cs,xaml}` in `A3-a` confirmed **0** WPF callers.)*
- **Impact:** Public API security/audit bypass and latent UI-thread hang hazard.
- **Reproduction Steps:** Inspect `AuthService.cs:103-148` vs `AdminUnlockEmployeeAsync`; calling `ClearLoginLockout` from a WPF Dispatcher context deadlocks on the first `await` resuming onto the blocked UI thread.
- **Proposed Fix:** Remove `ClearLoginLockout` from `IAuthService` (migrating any test callers to `AdminUnlockEmployeeAsync` in Phase 3/4), or make it `internal` test-only / add `EnsureAdmin()`, `AuditLog`, and `.ConfigureAwait(false)` on every internal `await`. *(Zero DB/package changes required.)*

---

#### `AUD-027` — `App.xaml.cs` Session-Transition & Restore-Guard Gaps (`SwitchUserAsync`, Forced Logout, Re-Entrancy, and `ShutdownMode` Recovery)
- **ID:** `AUD-027`
- **Resolution Status:** **`Fixed in B3`** (`6c1f709` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `Low`
- **Dimension:** 1 (Logic & Edge Cases), 5 (Failure Modes), & 7 (UI/UX Safety)
- **Location:** `CustomerIssuesManager/App.xaml.cs:367-395` (`HandleUnexpectedSessionClearedAsync`), `App.xaml.cs:793-838` (`SwitchUserAsync`), & `App.xaml.cs:1051-1180` (`RestoreDatabaseAndRefreshAsync`)
- **Root Cause:**
  1. `SwitchUserAsync` checks unsaved edits only on open `MainWindow`s (`lines 799-807`), omitting open `CaseDetailWindow`s (which can hold unsaved basic + `CaseTechnicalDetailsPanel` edits), omitting `HasActiveImportOrExportWindow()`, and omitting `SettingsWindow.PrepareForForceCloseWithoutShutdown()` before calling `window.Close()`. If a dirty `CaseDetailWindow` cancels `Closing`, `SwitchUserAsync` still executes `ClearCurrentUser()` and opens `LoginWindow`, leaving the prior user's `CaseDetailWindow` open with a cleared session.
  2. `HandleUnexpectedSessionClearedAsync` (`lines 367-382`) omits `CaseDetailWindow.PrepareForForceCloseForRestore()` (or equivalent force-close) before `window.Close()`, allowing a dirty `CaseDetailWindow` to intercept forced logout.
  3. `SwitchUserAsync` (`line 811`) sets `ShutdownMode = OnExplicitShutdown` before closing all windows and calling `ShowAuthFlowAsync()`; unlike `HandleUnexpectedSessionClearedAsync`, it lacks a `catch`/`finally` restoring `OnLastWindowClose` + `Shutdown()` if `ShowAuthFlowAsync()` throws, risking a headless zombie process with 0 windows.
  4. `RestoreDatabaseAndRefreshAsync` (`line 1094`) has no upfront `if (_isRestoringDatabase)` re-entrancy guard before its async pre-flight prompts and `CapturePreRestoreAuthFingerprintAsync()`.
- **Trigger Condition / Failure Scenario:** User clicks «تبديل المستخدم» while an unsaved `CaseDetailWindow` or active `ExcelImportWindow`/`SettingsWindow` is open, or an admin account is deactivated while editing a `CaseDetailWindow`.
- **Impact:** Unsaved `CaseDetailWindow` edits can be orphaned across user switch, forced logout can stall on a dirty detail window, or a failed auth transition can leave a windowless background process holding the single-instance mutex.
- **Reproduction Steps:** Open a `CaseDetailWindow`, modify a field without saving, then trigger `SwitchUserAsync()` from `DashboardWindow`/`MainWindow`; observe `SwitchUserAsync` never prompts `CaseDetailWindow` before closing windows and calling `ClearCurrentUser()`.
- **Proposed Fix:** Guard `SwitchUserAsync` with `HasActiveImportOrExportWindow()` and `CaseDetailWindow` unsaved-edits confirmation, call force-close preparation on `CaseDetailWindow` and `SettingsWindow` in both `SwitchUserAsync` and `HandleUnexpectedSessionClearedAsync`, add `try/finally` `ShutdownMode` recovery when `Windows.Count == 0`, and add an upfront `_isRestoringDatabase` re-entrancy guard in `RestoreDatabaseAndRefreshAsync`. *(Zero DB/package changes required.)*

---

#### `AUD-028` — `MainWindow` Never Populates or Clears `RelatedCasesPanel` on Normal Complaint Selection (Stale Cross-Case Display)
- **ID:** `AUD-028`
- **Resolution Status:** **`Fixed in B3`** (`181b3f5` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `High`
- **Dimension:** 1 (Logic & Edge Cases) & 7 (UI/UX Correctness)
- **Location:** `CustomerIssuesManager/MainWindow.xaml.cs:1750-1759` (`SelectCaseAsync`), `MainWindow.xaml.cs:1901-1906` (`LoadCaseDetails`), `MainWindow.xaml.cs:2312-2342` (`LoadCaseRelatedCollectionsAsync`), `MainWindow.xaml.cs:2359` (`RefreshCaseDataAsync`), & `MainWindow.xaml.cs:2560` (`SaveChangesAsync`)
- **Root Cause:** `LoadCaseRelatedCollectionsAsync` is the **only** method in `MainWindow` that queries `_caseService.GetRelatedCasesAsync(...)` and updates `RelatedCasesPanel.Visibility` / `RelatedCasesPanel.BindRelatedCases(...)`. However, `SelectCaseAsync`, `RefreshCaseDataAsync`, and `SaveChangesAsync` all pass `reloadRelatedCollections: false` to `LoadCaseDetails`, so `LoadCaseRelatedCollectionsAsync` is never called during normal case selection.
- **Trigger Condition / Failure Scenario:**
  1. Selecting any complaint in `MainWindow` leaves `RelatedCasesPanel` permanently `Collapsed`, hiding related complaints for the same subscriber/phone.
  2. If the user adds an action or saves a technical detail on Complaint A (which triggers `LoadCaseRelatedCollectionsAsync` and makes `RelatedCasesPanel` visible with A's related cases) and then selects Complaint B, `RelatedCasesPanel` is neither reloaded nor cleared — **Complaint A's related cases remain shown above Complaint B**.
- **Impact:** Related-complaints feature is invisible during normal browsing and displays wrong/stale complaints from a prior case after action/technical edits.
- **Reproduction Steps:** Select Complaint A (observe `RelatedCasesPanel` stays collapsed even if related cases exist); add a timeline action on A (panel appears with A's related cases); click Complaint B → A's related cases remain displayed over B.
- **Proposed Fix:** Load related cases asynchronously (guarded by `_selectCaseVersion` and `_isRestoringDatabase`) inside `SelectCaseAsync` and `RefreshCaseDataAsync`, and clear/collapse `RelatedCasesPanel` immediately when switching cases. *(Zero DB/package changes required.)*

---

#### `AUD-029` — Unprotected `async void` Event Handlers & Minor Timer Unsubscription Gap in `MainWindow`
- **ID:** `AUD-029`
- **Resolution Status:** **`Fixed in B3`** (`60ebb89` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `Low`
- **Dimension:** 6 (Error Handling) & 4 (Engineering & Architecture)
- **Location:** `CustomerIssuesManager/MainWindow.xaml.cs:204-205, 224-230, 239-245` (`WireChildPanels`), `MainWindow.xaml.cs:2470-2478` (`RefreshData`), `MainWindow.xaml.cs:3448` (`SaveButton_Click`), `MainWindow.xaml.cs:5684-5694` (`OnClosed`), & sibling `CustomerIssuesManager/CaseDetailWindow.xaml.cs:190-206` (`CaseActionsPanel.ActionsChanged`, `TechnicalDetailsPanel.TechnicalDetailsChanged`)
- **Root Cause:**
  1. Three `async void` event-handler lambdas in `WireChildPanels` (`CorrespondencesPanel.CorrespondenceDoubleClicked`, `CaseActionsPanel.ActionsChanged`, `TechnicalDetailsPanel.TechnicalDetailsChanged`), plus `async void RefreshData()` and `async void SaveButton_Click(...)`, omit outer `try/catch` guards. Any exception escaping an `async void` handler hits `App_DispatcherUnhandledException`, which displays a fatal error dialog and terminates the application (`Shutdown()`).
  2. `OnClosed` stops `_timer` but does not unsubscribe `_timer.Tick -= Timer_Tick` (unlike `_quickSearchDebounceTimer`), and `_caseDataLoadLock` (`SemaphoreSlim`) is never disposed.
- **Trigger Condition / Failure Scenario:** A transient DB/UI exception inside one of those `async void` handlers during child-panel refresh or save crashes the entire app instead of showing a recoverable notification.
- **Impact:** Unnecessary full-app termination on recoverable errors; minor timer delegate retention across repeated `DashboardWindow` ↔ `MainWindow` transitions.
- **Reproduction Steps:** Inspect `MainWindow.xaml.cs:204-245, 2470-2478, 3448, 5684-5694`.
- **Proposed Fix:** Wrap all `async void` handlers/lambdas in `try/catch` routing to `_notificationService.ShowError`, unsubscribe `_timer.Tick -= Timer_Tick`, and dispose `_caseDataLoadLock` in `OnClosed` after awaiting/cancelling pending work. *(Zero DB/package changes required.)*

---

#### `AUD-030` — `MainWindow` `SaveButton` / `Ctrl+S` & `CaseDetailWindow.SaveButton_Click` Bypass Unsaved Technical-Details Changes (+ `MainWindow` `Ctrl+Up`/`Ctrl+Down` Ignores Active Filters)
- **ID:** `AUD-030`
- **Resolution Status:** **`Fixed in B3`** (`b0e491d` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` *(bordering `High` in `CaseDetailWindow` where unsaved Tab 6 edits are silently discarded on close)* · Likelihood: `Medium`
- **Dimension:** 1 (Logic & Edge Cases) & 7 (UI/UX Safety)
- **Location:** `CustomerIssuesManager/MainWindow.xaml.cs:773-776` (`MainWindow_KeyDown` `Ctrl+S`), `MainWindow.xaml.cs:3448` (`SaveButton_Click`), `MainWindow.xaml.cs:841-868` (`NavigateToPreviousCaseAsync`, `NavigateToNextCaseAsync`), & sibling `CustomerIssuesManager/CaseDetailWindow.xaml.cs:2945-2954` (`SaveButton_Click`)
- **Root Cause:**
  1. While navigation/close flows correctly call `SaveAllPendingChangesAsync(...)` (which saves both basic fields and `TechnicalDetailsPanel.TrySavePendingChangesAsync()`), `MainWindow.SaveButton_Click` and `Ctrl+S` call `SaveChangesAsync()` directly, bypassing `TechnicalDetailsPanel` while displaying `"تم حفظ التغييرات بنجاح"`.
  2. **Worse sibling in `CaseDetailWindow`:** `CaseDetailWindow.SaveButton_Click` (`lines 2945-2954`) calls `SaveCaseAsync(openNewAfterSave: false)`, never invokes `TechnicalDetailsPanel.TrySavePendingChangesAsync()`, sets `_bypassCloseGuard = true`, and calls `CloseSafely(true)` — **silently discarding** any unsaved edits in Tab 6 (`CaseReadingErrorPanel`, `CaseTamperingPanel`, `CaseSubscriberTransferPanel`) even though `SaveAndCloseFromClosingGuardAsync` (`lines 396-423`) saves them. *(Additionally, `SaveCaseAsync` lines `3375-3383` overwrite `_currentCase.BusinessActivity`, `MeterCode`, and `ResponsibleEmployee` navigation properties with `null` in memory after `UpdateCaseAsync`.)*
  3. `MainWindow.NavigateToPreviousCaseAsync` and `NavigateToNextCaseAsync` (`Ctrl+Up`/`Ctrl+Down`) index into `_listFilterViewModel.AllCaseItems` instead of the currently filtered `CasesListBox.Items`, jumping to complaints hidden by the active search/filter.
- **Trigger Condition / Failure Scenario:** User edits fields in Tab 6 («بيانات العداد والنقل») and clicks «حفظ» (`CaseDetailWindow`) or «حفظ التغييرات» / `Ctrl+S` (`MainWindow`) expecting everything to save: `CaseDetailWindow` closes and permanently loses Tab 6 edits with zero prompt; `MainWindow` reports success while technical details remain unsaved. Or user filters the `MainWindow` sidebar list and presses `Ctrl+Down`, opening an unrelated filtered-out case.
- **Impact:** Silent data loss of unsaved Tab 6 edits on `CaseDetailWindow` Save; misleading save confirmation in `MainWindow`; confusing keyboard navigation when filters are active.
- **Reproduction Steps:** Open a complaint in `CaseDetailWindow`, edit a field in «بيانات العداد والنقل» (without saving inside the sub-tab), click «حفظ» → window closes without warning and Tab 6 edits are lost. In `MainWindow`, filter sidebar to 2 cases and press `Ctrl+Down` → jumps to unfiltered `AllCaseItems` neighbors.
- **Proposed Fix:** Route `MainWindow` `SaveButton_Click`/`Ctrl+S` through `SaveAllPendingChangesAsync(refreshAfterSave: true)`; in `CaseDetailWindow.SaveButton_Click`, invoke `TechnicalDetailsPanel.TrySavePendingChangesAsync()` when dirty before setting `_bypassCloseGuard = true` and closing (aborting close on failure); navigate `Ctrl+Up`/`Ctrl+Down` over `GetCurrentlyDisplayedCaseItems()`. *(Zero DB/package changes required.)*

---

#### `AUD-031` — Unprotected `async void` Handlers & Silent Unsaved-Form Loss in `CaseActionsTimelinePanel` (+ Sibling `CaseMeterFaultsPanel`)
- **ID:** `AUD-031`
- **Resolution Status:** **`Fixed in B3`** (`40b6155` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `Low`
- **Dimension:** 6 (Error Handling) & 7 (UI/UX Safety)
- **Location:** `CustomerIssuesManager/Controls/CaseActionsTimelinePanel.xaml.cs:322-355, 376-380, 535-545, 92-99`, sibling `CustomerIssuesManager/Controls/CaseMeterFaultsPanel.xaml.cs:419-449, 646-665`, & parent guard `CustomerIssuesManager/CaseDetailWindow.xaml.cs:345-346` (`HasAnyUnsavedChanges`)
- **Root Cause:**
  1. `CaseActionsTimelinePanel.RefreshActionsButton_Click` (`line 535`) and sibling `CaseMeterFaultsPanel.RefreshFaultsButton_Click` (`line 646`) are `async void` calling `ReloadCurrentCaseActionsAsync` / `ReloadCurrentCaseFaultsAsync` with **zero `try/catch`**; any DB error (or `AUD-011` clock-skew `ArgumentException` in `GetFaultsForCaseAsync`) crashes the application via `App_DispatcherUnhandledException`. Their `Add*`/`Edit*`/`MouseDoubleClick` `async void` callers (`ShowFormAsync`) also omit outer `try/catch`.
  2. `CaseActionsTimelinePanel.SaveActionButton_Click` (`line 395`) passes `originalStoredValue: null` to `CaseDateValidator.ValidateNotFutureDate` even when editing an existing action (`_editingAction != null`), mirroring `AUD-016`. **`A4` Second Pass confirmed all 4 Sprint 36–37 technical panels share this gap on edit:** `CaseMeterFaultsPanel.xaml.cs:489, 500`, `CaseReadingErrorPanel.xaml.cs:319, 327`, `CaseSubscriberTransferPanel.xaml.cs:381`, and `CaseTamperingPanel.xaml.cs:314` (alongside Core validators in `AUD-016`).
  3. `CaseActionsTimelinePanel` tracks `_isFormDirty` only for its own Cancel/Esc button and is not checked by `MainWindow.HasAnyUnsavedChanges()`, so switching complaints silently discards an open dirty action form via `HideFormSilently()`.
- **Trigger Condition / Failure Scenario:** Clicking «تحديث» in the Timeline or Meter Faults tab during a transient SQLite lock/error (or clock skew) crashes the app; switching complaints while typing a new action silently discards the draft.
- **Impact:** Unhandled crash on panel refresh error and silent loss of unsaved inline action drafts on case switch.
- **Reproduction Steps:** Inspect `CaseActionsTimelinePanel.xaml.cs:535-550`, `CaseMeterFaultsPanel.xaml.cs:646-665`, and `MainWindow.xaml.cs:450-454`.
- **Proposed Fix:** Wrap `Refresh*Button_Click` and `ShowFormAsync` callers in `try/catch` in both panels, pass existing stored dates as `originalStoredValue` on edit, and expose `CaseActionsTimelinePanel.HasUnsavedChanges` to parent `MainWindow` / `CaseDetailWindow` navigation guards. *(Zero DB/package changes required.)*

#### `AUD-032` — `CaseDetailWindow.RefreshCategoriesAsync` Mutates `CategoryComboBox` Without `_isLoading = true` (False Dirty Flag & Validation Flash)
- **ID:** `AUD-032`
- **Resolution Status:** **`Fixed in B3`** (`41f12a5` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `Medium`
- **Dimension:** 1 (Logic & Edge Cases) & 7 (UI/UX Safety)
- **Location:** `CustomerIssuesManager/CaseDetailWindow.xaml.cs:2602-2633` (`RefreshCategoriesAsync`, contrast `RefreshLookupsAsync` at `lines 2678-2690`)
- **Root Cause:** `RefreshCategoriesAsync` replaces `CategoryComboBox.ItemsSource` and reassigns `CategoryComboBox.SelectedValue` without wrapping the update in `_isLoading = true; try { ... } finally { _isLoading = prevLoading; }` (unlike `RefreshLookupsAsync` directly below it). Replacing `ItemsSource` synchronously clears `SelectedItem` and triggers `CategoryComboBox.SelectionChanged` (`line 732`) while `_isLoading == false`.
- **Trigger Condition / Failure Scenario:** While an untouched `CaseDetailWindow` is open (especially in Add mode or Edit mode), an Admin saves changes in `ManageCategoriesWindow` triggering `RefreshCategoriesAsync()`. `CategoryComboBox.SelectionChanged` runs, calls `ValidationHelper.ValidateRequiredComboBox(CategoryComboBox, "التصنيف")` (flashing a bogus red error), and calls `MarkDirty()` (`_hasUnsavedChanges = true`).
- **Impact:** Closing the untouched `CaseDetailWindow` unexpectedly prompts for unsaved changes, and a clean form falsely displays a category validation error. *(Minor sibling UI note: `AuditLogDataGrid_MouseDoubleClick` at `line 2899` omits the `FindParent<DataGridRow>` guard present on sibling tabs.)*
- **Reproduction Steps:** Open `CaseDetailWindow` in Add mode without typing anything, trigger `RefreshCategoriesAsync()`, observe `CategoryComboBox` flashes a red required-field error and closing prompts `"تعديلات غير محفوظة"`.
- **Proposed Fix:** Guard `CategoryComboBox.ItemsSource`/`SelectedValue` updates in `RefreshCategoriesAsync` with `bool prevLoading = _isLoading; _isLoading = true; try { ... } finally { _isLoading = prevLoading; }` matching `RefreshLookupsAsync`, and add `FindParent<DataGridRow>` check in `AuditLogDataGrid_MouseDoubleClick`. *(Zero DB/package changes required.)*

#### `AUD-033` — `SettingsWindow` Hardcodes Absolute Default `CustomAttachmentsFolder` (Breaking Portable Mode) and Persists Settings Before Calling `ValidateSettings()`
- **ID:** `AUD-033`
- **Resolution Status:** **`Fixed in B3`** (`3a54818` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `High` *(occurs every time an Admin opens `SettingsWindow` and clicks «حفظ الإعدادات»)*
- **Dimension:** 10 (Environment & Deployment) & 2 (Data Integrity)
- **Location:** `CustomerIssuesManager/SettingsWindow.xaml.cs:161-163` (`LoadCurrentSettings`), `SettingsWindow.xaml.cs:397-405` (`ResetAttachmentsFolder_Click`), & `SettingsWindow.xaml.cs:1949-1970` (`SaveSettings_Click`)
- **Root Cause:**
  1. Even when `settings.json` stores `CustomAttachmentsFolder = ""` (meaning default relative `Attachments`), `LoadCurrentSettings()` (`lines 161-163`) and `ResetAttachmentsFolder_Click()` (`line 404`) populate `CustomAttachmentsFolderTextBox.Text` with the **resolved absolute path** (e.g., `E:\PortableApp\Attachments`). Clicking «حفظ الإعدادات» — even just to toggle notifications or retention — persists that hardcoded absolute path into `settings.json`, contradicting the XAML label (`"اتركه فارغاً لاستخدام المجلد الافتراضي Attachments"`) and breaking Portable Mode when a USB drive/folder changes path or drive letter.
  2. `SaveSettings_Click` (`lines 1954-1966`) writes all values via `SaveAllSettings(...)` **before** calling `_settingsService.ValidateSettings()`; if validation fails, the invalid settings (such as an overlapping path) remain persisted in `settings.json`. *(Also note: `PrepareForForceCloseWithoutShutdown()` at `line 111` clears `_isBackupOrRestoreInProgress = false` immediately on live Admin demotion while an async backup/maintenance task may still be running.)*
- **Trigger Condition / Failure Scenario:** Portable Mode user on `E:\App\` opens Settings, toggles `ShowNotifications`, clicks Save, then moves the USB stick to a PC where it mounts as `F:\App\` — `settings.json` now points attachments to non-existent `E:\App\Attachments`.
- **Impact:** Silent breakage of Portable Mode attachments path on any settings save; invalid settings persisted when `ValidateSettings()` returns `false`.
- **Reproduction Steps:** Start in Portable Mode (`CustomAttachmentsFolder = ""`), open `SettingsWindow`, click «حفظ الإعدادات» without changing the folder, inspect `settings.json` → `CustomAttachmentsFolder` is now hardcoded to the absolute path.
- **Proposed Fix:** Leave `CustomAttachmentsFolderTextBox.Text` empty (with placeholder/helper text) when using the default folder and clear it in `ResetAttachmentsFolder_Click`; validate candidate settings (including `AUD-009` overlap/drive-root checks) **before** calling `SaveAllSettings(...)`. *(Zero DB/package changes required.)*

---

#### `AUD-035` — `AllCasesWindow` Misses `detailWindow.HasChildChanges` Reload & Live `SessionChanged` Admin-Demotion Cleanup
- **ID:** `AUD-035`
- **Resolution Status:** **`Fixed in B3`** (`0c83650` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `Medium`
- **Dimension:** 1 (Logic & Edge Cases) & 7 (UI/UX Safety)
- **Location:** `CustomerIssuesManager/AllCasesWindow.xaml.cs:882-886` (`CasesDataGrid_MouseDoubleClick`) & `AllCasesWindow.xaml.cs:160-175` (constructor — missing `SessionChanged`)
- **Root Cause:**
  1. When opening `CaseDetailWindow` from `AllCasesWindow`, `CasesDataGrid_MouseDoubleClick` checks only `if (detailWindow.ShowDialog() == true)`, omitting `|| detailWindow.HasChildChanges` (unlike `DashboardWindow.xaml.cs:1066, 1332`). Edits made exclusively to attachments, correspondences, timeline actions, or Tab 6 technical details followed by closing `CaseDetailWindow` (`DialogResult == false`, `HasChildChanges == true`) never refresh `AllCasesWindow` or propagate `HasChanges = true`.
  2. `AllCasesWindow` does not subscribe to `_currentUserSession.SessionChanged`, leaving `AdminBulkActionsBar` and `ImportExcelButton` visible if an Admin is demoted while the window stays open *(backend `BulkCaseOperationsService` enforces `EnsureAdmin()`, so this is stale UI rather than an authorization bypass)*.
- **Trigger Condition / Failure Scenario:** User double-clicks a complaint in `AllCasesWindow`, adds a meter fault or attachment in `CaseDetailWindow`, clicks «إغلاق»/`Esc`, and returns to `AllCasesWindow` (and its parent caller) — no refresh occurs and `HasChanges` remains `false`.
- **Impact:** Stale complaint counts/summaries and missed parent refreshes after child-record edits.
- **Reproduction Steps:** Open `AllCasesWindow`, double-click a case, add an attachment or action inside `CaseDetailWindow`, close without modifying basic fields → `AllCasesWindow.HasChanges` stays `false`.
- **Proposed Fix:** Change line `882` to `if (detailWindow.ShowDialog() == true || detailWindow.HasChildChanges)`, and subscribe/unsubscribe `_currentUserSession.SessionChanged` in `AllCasesWindow` to refresh `InitializeAdminBulkUi()`. *(Minor sibling polish logged in `FlexibleReportBuilderWindow`: guard `SetPreviewLoading(false)` with `ReferenceEquals(_previewCts, cts)` at `line 436` and wrap the `SessionChanged` async lambda at `line 726` in `try/catch`; in `ExcelImportWindow`, dispose/null `_activeCts` before the post-import preview refresh at `line 403` so the Cancel button hides immediately.)* *(Zero DB/package changes required.)*

---

#### `AUD-037` — Cross-Window Refresh Propagation Gaps After Category, Lookup & Employee Mutations
- **ID:** `AUD-037`
- **Resolution Status:** **`Fixed in B3`** (`e5cd65e` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `Medium`
- **Dimension:** 1 (Logic & Edge Cases) & 7 (UI/UX Correctness)
- **Location:** `CustomerIssuesManager/App.xaml.cs:1505-1546` (`RefreshCategoriesAcrossOpenWindowsAsync`, `RefreshLookupsAcrossOpenWindowsAsync`), `CustomerIssuesManager/ManageEmployeesWindow.xaml.cs:15-576` (missing `HasChanges` / refresh call), `CustomerIssuesManager/AllCasesWindow.xaml.cs` (missing refresh methods), & `CustomerIssuesManager/FlexibleReportBuilderWindow.xaml.cs` (missing refresh methods)
- **Root Cause:**
  1. `App.RefreshCategoriesAcrossOpenWindowsAsync()` refreshes `MainWindow`, `AdvancedSearchWindow`, `CaseDetailWindow`, and `DashboardWindow`, **but omits `AllCasesWindow` and `FlexibleReportBuilderWindow`**.
  2. `App.RefreshLookupsAcrossOpenWindowsAsync()` refreshes `MainWindow` and `CaseDetailWindow`, **but omits `FlexibleReportBuilderWindow`** (which caches lookup filter combos at load).
  3. `ManageEmployeesWindow` exposes no `HasChanges` flag and there is no `App.RefreshEmployeesAcrossOpenWindowsAsync()`, so adding, renaming, or deactivating an employee never updates open `MainWindow`, `CaseDetailWindow`, `AllCasesWindow`, `AuditLogWindow`, or `FlexibleReportBuilderWindow` employee selectors.
- **Trigger Condition / Failure Scenario:** Admin leaves `AllCasesWindow` or `FlexibleReportBuilderWindow` open while adding/deactivating a category, lookup, or employee; dropdown filters and assignment lists remain stale until the window is closed and reopened.
- **Impact:** Stale filter/assignment lists across concurrent open windows; newly created categories/lookups/employees cannot be picked or filtered immediately.
- **Reproduction Steps:** Open `FlexibleReportBuilderWindow`, then open `ManageLookupsWindow` or `ManageCategoriesWindow` from `DashboardWindow`, add an item, save and close → return to `FlexibleReportBuilderWindow`; new item is absent from filter dropdowns.
- **Proposed Fix:** Add `RefreshCategoriesAsync`/`RefreshLookupsAsync`/`RefreshEmployeesAsync` to `AllCasesWindow` and `FlexibleReportBuilderWindow` (plus `RefreshEmployeesAsync` on `MainWindow`, `CaseDetailWindow`, `AuditLogWindow`), add `HasChanges` + `App.RefreshEmployeesAcrossOpenWindowsAsync()` for `ManageEmployeesWindow`, and wire all three into `App.xaml.cs:1505-1546`. *(Zero DB/package changes required.)*

---

#### `AUD-038` — `GenerateWordLetterDialog` (& 12 Sibling WPF Export Handlers) Misclassify `FileNotFoundException`/`DirectoryNotFoundException` as "Open in Another Program" (+ Missing `Closing` Guard Mid-Generation)
- **ID:** `AUD-038`
- **Resolution Status:** **`Fixed in B3`** (`68ceec1` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Medium` · Likelihood: `Low–Medium`
- **Dimension:** 6 (Error Handling) & 4 (Concurrency / Modal Safety)
- **Location:** `CustomerIssuesManager/GenerateWordLetterDialog.xaml.cs:45-47, 118, 191, 256-288` (`GenerateButton_Click`, `LoadActiveEmployeesAsync`, `PlaceholdersDataGrid_MouseDoubleClick`), plus **`A4` Second-Pass sibling `catch (IOException)` export/save handlers across 5 windows (`13` sites total):** `CustomerIssuesManager/AuditLogWindow.xaml.cs:400`, `CustomerIssuesManager/CaseDetailWindow.xaml.cs:2459`, `CustomerIssuesManager/DashboardWindow.xaml.cs:1656, 1721, 1784, 1851`, `CustomerIssuesManager/ExcelImportWindow.xaml.cs:154`, & `CustomerIssuesManager/MainWindow.xaml.cs:4869, 5148, 5206, 5275, 5335`
- **Root Cause:**
  1. `catch (IOException)` catches `FileNotFoundException` and `DirectoryNotFoundException` (both derive from `IOException`) and unconditionally tells the user: `"تعذر حفظ الملف لأن الملف مفتوح حالياً في برنامج آخر (مثل Microsoft Word / Excel / Edge)"` — misdirecting users when a template `.docx` file or target directory is deleted/moved/disconnected before save *(contrast `MoveAttachmentDialog.xaml.cs:267`, which handles `FileNotFoundException` before `IOException`)*.
  2. `GenerateWordLetterDialog` registers no `Closing` handler blocking `X`/`Alt+F4` while `_isGenerating == true` (so users can close the dialog mid-generation while `GenerateLetterFromTemplateAsync` commits the correspondence/attachment in the background, bypassing `HasDataChanges` refresh).
  3. Minor siblings in `GenerateWordLetterDialog`: `LoadActiveEmployeesAsync` (`line 118`) silently swallows exceptions (`catch {}`), and `PlaceholdersDataGrid_MouseDoubleClick` (`line 191`) omits a `FindParent<DataGridRow>` guard and calls `Clipboard.SetText` directly instead of `ClipboardHelper.SetText`.
- **Trigger Condition / Failure Scenario:** Delete or rename the selected `.docx` template file after opening `GenerateWordLetterDialog`, or pick a destination on a disconnected drive/removed folder across any of the 6 export windows → misleading locked-file dialog appears. Or click `X` mid-generation in `GenerateWordLetterDialog`.
- **Impact:** Misleading recovery instructions on missing templates/paths across 6 windows (13 sites); missed parent refresh if `GenerateWordLetterDialog` is closed mid-generation.
- **Reproduction Steps:** Open `GenerateWordLetterDialog`, move/delete the selected template `.docx` file externally, click «إنشاء وحفظ الخطاب» and pick a destination → shows `"الملف مفتوح حالياً في برنامج آخر"`.
- **Proposed Fix:** Catch `FileNotFoundException` and `DirectoryNotFoundException` **before** `IOException` with accurate Arabic messages across all 13 sites (shared helper recommended in Phase 3/4), add a `Closing` guard (`if (_isGenerating) e.Cancel = true;`) in `GenerateWordLetterDialog`, log/surface employee-load errors, and use `FindParent<DataGridRow>` + `ClipboardHelper.SetText`. *(Zero DB/package changes required.)*

---

### 2.4 Low Severity Findings

#### `AUD-008` — Hardcoded `DateTime.Today`/`DateTime.UtcNow` and `DateTimeKind.Local` Re-Tagging Mismatch in `[NotMapped]` Model Properties
- **ID:** `AUD-008`
- **Resolution Status:** **`Fixed in B2`** (`8d61784` · `2027-01-02`)
- **Label:** **`Potential (Latent)`**
- **Severity & Likelihood:** Severity: `Low` · Likelihood: `Low` *(A2-b confirmed `AuthService` consistently assigns `UtcDateTime` from `TimeProvider.GetUtcNow()`)*
- **Dimension:** 1 (Logic & Edge Cases / Time Handling)
- **Location:** `CustomerIssuesManager.Core/Models/Correspondence.cs:62-67` (`IsExpectedReplyOverdue`) & `CustomerIssuesManager.Core/Models/Employee.cs:40-44` (`IsCurrentlyLockedOut`)
- **Root Cause:** `Correspondence.IsExpectedReplyOverdue` compares against `DateTime.Today` directly, and `Employee.IsCurrentlyLockedOut` calls `DateTime.SpecifyKind(LockoutEndUtc.Value, DateTimeKind.Utc)` without converting `DateTimeKind.Local` via `.ToUniversalTime()` and compares against `DateTime.UtcNow`.
- **Trigger Condition / Failure Scenario:** Assigning a `Local` `DateTime` in memory to `Employee.LockoutEndUtc` shifts expiry by the local UTC offset; midnight/DST tests cannot inject `TimeProvider` into `[NotMapped]` properties.
- **Impact:** Minor time-kind fragility in in-memory callers/tests.
- **Reproduction Steps:** Construct `new Employee { Name = "x", PerformanceNumber = "1", LockoutEndUtc = DateTime.Now.AddMinutes(-1) }` on a UTC+2 machine → `IsCurrentlyLockedOut` returns `true`.
- **Proposed Fix:** Mirror `AppDbContext`'s `Local` → `.ToUniversalTime()` conversion in `Employee.IsCurrentlyLockedOut` and expose optional reference-time helper overloads. *(Zero DB/package changes required.)*

---

#### `AUD-034` — `DashboardWindow.UpdateProgressBars` Fails to Reset `InProgressProgressBar.Value` When `TotalCases == 0`
- **ID:** `AUD-034`
- **Resolution Status:** **`Verified / Guarded in B3`** (`eb7480a` · `2027-01-02`; `InProgressProgressBar.Value = 0;` already existed from `60c86f8`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Low` · Likelihood: `Low`
- **Dimension:** 1 (Logic & Edge Cases) & 7 (UI/UX Correctness)
- **Location:** `CustomerIssuesManager/DashboardWindow.xaml.cs:402-408` (`UpdateProgressBars`)
- **Root Cause:** When `statistics.TotalCases == 0`, the `else` branch resets `NewCasesProgressBar`, `SolvedProgressBar`, and `ClosedProgressBar` to `0`, but omits `InProgressProgressBar.Value = 0;`.
- **Trigger Condition / Failure Scenario:** After deleting the last complaint or restoring an empty database backup via `ReloadAfterDatabaseRestoreAsync()`, `InProgressLabel` displays `"0"` while `InProgressProgressBar` remains stuck at its previous non-zero percentage.
- **Impact:** Stale progress bar rendering on zero-complaint state.
- **Reproduction Steps:** Load Dashboard with 1 `قيد التنفيذ` complaint (`InProgressProgressBar.Value = 100`), soft-delete it via Recycle Bin or restore an empty DB → label reads `0` while progress bar remains at `100%`.
- **Proposed Fix:** Add `InProgressProgressBar.Value = 0;` in the `else` branch of `UpdateProgressBars`. *(Zero DB/package changes required.)*

---

#### `AUD-036` — Missing `_isBusy` Close Guards on `Escape`/Demotion Close (`RecycleBinWindow` & Admin Management Windows) (+ `SubscriberProfileWindow` Missing Phone Validation)
- **ID:** `AUD-036`
- **Resolution Status:** **`Fixed in B3`** (`2933718` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Low` · Likelihood: `Low`
- **Dimension:** 4 (Concurrency / Re-Entrancy) & 1 (Validation Parity)
- **Location:** `CustomerIssuesManager/RecycleBinWindow.xaml.cs:96-112, 121-130, 560-590` (`CurrentUserSession_SessionChanged`, `RecycleBinWindow_PreviewKeyDown`, `ExecuteRecycleBinActionAsync`), sibling admin windows `CustomerIssuesManager/ManageCategoriesWindow.xaml.cs:67, 106, 342`, `CustomerIssuesManager/ManageEmployeesWindow.xaml.cs:67` (plus `CloseWindowButton IsCancel="True"` closing over an open inline form), `CustomerIssuesManager/ManageLookupsWindow.xaml.cs:88-96`, & `CustomerIssuesManager/SubscriberProfileWindow.xaml.cs:310-355` (`EditCustomerInfoButton_Click`)
- **Root Cause:**
  1. `RecycleBinWindow_PreviewKeyDown` closes on `Escape` without checking `if (!_isBusy)` (unlike `AllCasesWindow`, `ExcelImportWindow`, `FlexibleReportBuilderWindow`, and `MonthlyReportDialog`); `CurrentUserSession_SessionChanged` likewise calls `Close()` without deferring if `_isBusy` during a destructive permanent-delete/empty operation.
  2. Sibling admin windows `ManageCategoriesWindow`, `ManageEmployeesWindow`, and `ManageLookupsWindow` similarly close immediately on live `SessionChanged` demotion or `Escape`/`IsCancel` without checking `_isActionInProgress` or active `LookupListEditorControl` busy state (`ManageCategoriesWindow.SaveCategoryButton_Click:342` also checks `_isActionInProgress` without ever setting it, though `BusyScope` disables the button; `ManageEmployeesWindow` has no `PreviewKeyDown` Escape handler, so `Esc` closes the entire window instead of the open inline form; `ManageEmployeesWindow.LoadEmployees():172` resets the grid to unfiltered `_allEmployees`, silently dropping an active `SearchTextBox` filter).
  3. `ExecuteRecycleBinActionAsync` calls `LoadRecycleBinAsync()`, whose own `finally` resets `_isBusy = false` **before** `RefreshOpenWindowsAfterRecycleBinChangesAsync()` completes, leaving a brief re-entrancy window.
  4. `SubscriberProfileWindow.EditCustomerInfoButton_Click` saves `EditPhoneTextBox.Text` without calling `ValidationHelper.ValidatePhoneNumber(...)` (unlike `CustomersWindow.SaveCustomerButton_Click:355` and `CaseDetailWindow`).
- **Trigger Condition / Failure Scenario:** Pressing `Escape` during `EmptyRecycleBinAsync`, or saving arbitrary non-numeric phone text from `SubscriberProfileWindow`.
- **Impact:** Premature window close mid-action or inconsistent phone-format validation between subscriber edit screens.
- **Reproduction Steps:** Inspect `RecycleBinWindow.xaml.cs:109, 121, 587` and `SubscriberProfileWindow.xaml.cs:325-355`.
- **Proposed Fix:** Guard `Escape` close with `!_isBusy` in `RecycleBinWindow`, avoid clearing `_isBusy` inside `LoadRecycleBinAsync` when called from `ExecuteRecycleBinActionAsync`, add busy guards on admin window `SessionChanged`/`Esc` closes, preserve `SearchTextBox` filter in `ManageEmployeesWindow.LoadEmployees()`, and validate `EditPhoneTextBox` via `ValidationHelper.ValidatePhoneNumber` in `SubscriberProfileWindow`. *(Zero DB/package changes required.)*

---

#### `AUD-039` — `MoveAttachmentDialog.FindParent<T>` Calls `VisualTreeHelper.GetParent` Without `Visual`/`Visual3D` Check Inside Unguarded `async void`
- **ID:** `AUD-039`
- **Resolution Status:** **`Fixed in B3`** (`1805d03` · `2027-01-02`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Low` · Likelihood: `Low`
- **Dimension:** 6 (Error Handling)
- **Location:** `CustomerIssuesManager/MoveAttachmentDialog.xaml.cs:190-198, 343-354` (`TargetCasesDataGrid_MouseDoubleClick`, `FindParent<T>`)
- **Root Cause:** Unlike sibling `AuditLogWindow.xaml.cs:288` and `PendingCorrespondencesWindow.xaml.cs:419` (which check `current is Visual || current is Visual3D` and fall back to `LogicalTreeHelper.GetParent`), `MoveAttachmentDialog.FindParent<T>` calls `VisualTreeHelper.GetParent(child)` unconditionally inside an `async void` `MouseDoubleClick` handler with no `try/catch`.
- **Trigger Condition / Failure Scenario:** Double-clicking a non-`Visual` `ContentElement` (e.g., `Run`) inside `TargetCasesDataGrid` throws `InvalidOperationException` straight to `App_DispatcherUnhandledException`.
- **Impact:** Unnecessary unhandled exception crash on double-clicking a non-Visual cell element.
- **Reproduction Steps:** Inspect `MoveAttachmentDialog.xaml.cs:352` vs `PendingCorrespondencesWindow.xaml.cs:419`.
- **Proposed Fix:** Match `PendingCorrespondencesWindow.FindParent<T>` by guarding `current is Visual || current is Visual3D` with `LogicalTreeHelper.GetParent` fallback. *(Zero DB/package changes required.)*

---

#### `AUD-040` — User Guide Build Scripts: Unresolved Relative `OutputPdf` for Word COM, Non-Atomic `shutil.move`, & Minor Re-Run/Cleanup Gaps
- **ID:** `AUD-040`
- **Resolution Status:** **`Fixed in B3`** (`ba1784e` · `2027-01-02`; AST + Python idempotency verified in `%TEMP%`)
- **Label:** **`Confirmed by code reading`**
- **Severity & Likelihood:** Severity: `Low` · Likelihood: `Low` *(tooling-only; does not affect runtime desktop app or user data; Word COM `try`/`finally` cleanup verified solid)*
- **Dimension:** 10 (Environment & Deployment) & 11 (Maintainability / Build Tooling)
- **Location:** `scripts/build-user-guide.ps1:88-90, 103, 172, 259-261` & `scripts/postprocess_docx_rtl.py:244-255, 646-660, 841`
- **Root Cause:**
  1. `scripts/build-user-guide.ps1:172` passes `$OutputPdf` to Word COM `ExportAsFixedFormat` without resolving it via `[IO.Path]::GetFullPath(...)` (unlike `$resolvedDocx` at `line 107`), so relative `-OutputPdf` paths resolve against Microsoft Word's default save directory instead of PowerShell's CWD. Only `$OutputDocx`'s parent directory is created (`lines 88-90`), and failed Python post-processing (`line 103`) or out-of-range page counts (`lines 259-261`) leave unprocessed/partial output files on disk. *(Note: Word COM `try`/`finally` cleanup — `doc.Close`, `word.Quit`, `FinalReleaseComObject`, double `GC.Collect`, and PID-diff lingering `WINWORD.EXE` kill — is properly implemented.)*
  2. `scripts/postprocess_docx_rtl.py:841` uses `shutil.move(tmp_path, docx_path)`, which on Windows silently falls back to non-atomic `copy2` + `unlink` when `docx_path` already exists (instead of atomic `os.replace`). Additionally, `register_header_footer` (`lines 646-660`) appends duplicate `rels` entries if run twice on the same `.docx`, and `update_styles_xml` (`lines 244-255`) appends `rPrDefault` after an existing `pPrDefault` if `docDefaults` lacked `rPrDefault`.
- **Trigger Condition / Failure Scenario:** Invoking `build-user-guide.ps1 -OutputPdf "out\guide.pdf"` writes to Word's default directory or fails if `out\` does not exist; interrupting `postprocess_docx_rtl.py` during overwrite on Windows is non-atomic.
- **Impact:** Minor build-tooling fragility when invoking scripts with custom relative paths or aborting mid-run; zero runtime app impact.
- **Reproduction Steps:** Inspect `scripts/build-user-guide.ps1:88-90, 172` and `scripts/postprocess_docx_rtl.py:646-660, 841`.
- **Proposed Fix:** Resolve `$OutputPdf` via `[IO.Path]::GetFullPath`, create its parent directory if missing, clean up partial DOCX/PDF on failure in `build-user-guide.ps1`, switch `shutil.move` to `os.replace`, deduplicate `header_guide.xml`/`footer_guide.xml` relationships, and insert `rPrDefault` before `pPrDefault` in `postprocess_docx_rtl.py`. *(Zero DB/package changes required.)*

---

## Section 3 — Second-Pass Sibling-Defect Summary (Complete — Pass A Final)

| # | Defect Pattern Swept | Scope / Files Checked | Result (New or Expanded Findings) |
| :-: | :--- | :--- | :--- |
| **1** | `catch (IOException)` masking `FileNotFoundException` / `DirectoryNotFoundException` (`AUD-038`) | All `.cs` in `Core` & `WPF` (25 `catch (IOException)` blocks) | **Expanded `AUD-038`:** Confirmed **13** WPF export/save handlers across **6** windows (`GenerateWordLetterDialog:269`, `AuditLogWindow:400`, `CaseDetailWindow:2459`, `DashboardWindow:1656,1721,1784,1851`, `ExcelImportWindow:154`, `MainWindow:4869,5148,5206,5275,5335`) lack preceding `FileNotFoundException`/`DirectoryNotFoundException` catches. (`MoveAttachmentDialog:278` handles `FileNotFoundException`.) |
| **2** | Unguarded `async void` event handlers & `+= async` lambdas (`AUD-029`, `AUD-031`, `AUD-039`) | All `.cs` in `Core` & `WPF` (`203` `async void` methods; `5` `+= async` lambdas) | **0 additional siblings beyond `AUD-029`/`AUD-031`/`AUD-039`.** Confirmed all **5** unguarded `+= async (_, _) =>` lambdas are in `MainWindow.xaml.cs:213,236,252` & `CaseDetailWindow.xaml.cs:195,208` (`AUD-029`); other `NO_TRY` handlers delegate to `try/catch`-wrapped helpers except `CaseActionsTimelinePanel`/`CaseMeterFaultsPanel` (`AUD-031`) and `MoveAttachmentDialog` (`AUD-039`). |
| **3** | Missing `_isBusy` guards on `Closing` / `Escape` / `SessionChanged` demotion (`AUD-027`, `AUD-036`) | All `12` WPF `SessionChanged` subscribers + `AllCasesWindow`/`ExcelImportWindow` | **0 additional siblings.** Confirmed `AllCasesWindow` & `ExcelImportWindow` omit `SessionChanged` (`AUD-035`), `RecycleBinWindow` & 3 admin windows omit busy guards (`AUD-036`), and `SwitchUserAsync`/`HandleUnexpectedSessionClearedAsync` omit `CaseDetailWindow` dirty/force-close (`AUD-027`). |
| **4** | Missing `originalStoredValue` on `ValidateNotFutureDate` / deactivated lookup edits (`AUD-016`, `AUD-031`) | All `ValidateNotFutureDate(` call sites across `Core` & `WPF` | **Expanded `AUD-016` & `AUD-031`:** Uncovered **4** Sprint 36–37 panel siblings (`CaseMeterFaultsPanel:489,500`, `CaseReadingErrorPanel:319,327`, `CaseSubscriberTransferPanel:381`, `CaseTamperingPanel:314`) + **2** Core validator siblings (`CaseMeterFaultCalculator:149,164`, `CaseTechnicalDetailsService:105,111,964`). Verified `CaseService:753,762`, `CaseEditorViewModel:409,423`, & `CorrespondenceDialog:342,357` pass `originalStoredValue` correctly. |
| **5** | Silent discard of unsaved child-panel edits (`AUD-030`, `AUD-031`) & Save-before-Validate (`AUD-033`) | All `HasUnsavedChanges`, `TrySavePendingChangesAsync`, `SaveAllSettings`, `ValidateSettings` sites | **0 additional siblings.** Confirmed `CaseDetailWindow.SaveButton_Click` & `MainWindow` `Save`/`Ctrl+S` bypass Tab 6 (`AUD-030`), `CaseActionsTimelinePanel` isn't wired to parent guards (`AUD-031`), and only `SettingsWindow.xaml.cs:2007` calls `SaveAllSettings` before `ValidateSettings` (`AUD-033`). |
| **6** | Missing `busy_timeout`/retry on `BackupDatabase` or WAL-mode `SqliteOpenMode.ReadOnly` opens (`AUD-001`, `AUD-012`) | All `BackupDatabase(`, `SqliteOpenMode.ReadOnly`, `busy_timeout` sites in `Core` | **Confirmed line-level exactness (`AUD-001`, `AUD-012`):** `DatabaseMaintenanceService` sets `busy_timeout` on all 6 write connections; **both** `BackupDatabase()` sites (`BackupService:3069`, `LegacyDataMigrationService:427`) lack `busy_timeout`/retry. All 9 `SqliteOpenMode.ReadOnly` sites (`BackupService` ×6, `DatabaseMaintenanceService` ×1, `DatabaseMigrationService` ×1, `LegacyDataMigrationService` ×1) are exposed when opening WAL-flagged `.db` files on read-only media. |
| **7** | Cross-window refresh gaps (`AUD-037`) & `DiagnosticWindow` log filename mismatch | `App.xaml.cs` + `DiagnosticWindow.xaml.cs` | **0 additional siblings.** Fixed in `B3` (`e5cd65e` for `AUD-037`, `f1d0f28` for `DiagnosticWindow` `app_yyyy-MM-dd.log` + lightweight `GetCaseStatisticsAsync()` count). |
| **8** | Stray `ADR-01` forbidden terms («قضية»/«مشكلة»/colloquialisms) across user-facing strings (`AUD-006`) | All `.cs` & `.xaml` in `Core` & `WPF` (comments excluded) | **Expanded `AUD-006`:** Uncovered **`BackupService.cs:1084`** (`"قضية #{caseId}"`) plus confirmed exact lines for all previously logged `Core`/`WPF` hits. Non-bug Sprint 40 note: `packaging/installer.iss:29` `AppNameArabic` still reads `"نظام إدارة مشاكل العملاء"`. |
| **9** | `Progress<T>` + `CancellationTokenSource.Dispose()` (`AUD-002`) & `ClearLoginLockout` callers (`AUD-026`) | All `49` test files + all `Core`/`WPF` files | **0 additional `AUD-002` crashes or `AUD-026` callers.** `Sprint26:631` & `Sprint30B:415` use safe synchronous progress helpers; `Sprint28A:330` & `Sprint30C:521` have minor unlocked `List<T>.Add` inside `Progress<T>` callbacks; **0** `ClearLoginLockout` callers exist across the entire solution (`Core`, `WPF`, `Tests`). |
| **10** | Prior Pass `A2-b`–`A3-b2` sweeps (SQLite `decimal`-as-`TEXT`, `OnDelete(Cascade)` guards, `!IsDeleted`, `TimeProvider`) | All `Core/Services/` (`87`) & `WPF` (`138`) | Confirmed **0** SQL-side `OrderBy`/`Sum`/`Min`/`Max` on `decimal` columns; confirmed soft-delete/linked-case guards protect `AUD-005` FKs; logged `AUD-019` (`!IsDeleted` in PDF/Word/Dossier/Print), `AUD-011` (`MapToDto` clock skew), and `AUD-021`/`AUD-025` (`ActiveCasesUnknownAge` / `v2.0` output parity). |

---

## Section 4 — Explicit «Not Reviewed / Not Tested» Disclosure, Coverage Gaps & Backlog Cross-References

### 4.1 Not Executed / Not Verified in Headless Read-Only Pass A (Manual Operator Gate)
- **Live interactive WPF click-through** on Windows (focus order, tabbing, keyboard shortcuts, modal stacking, drag-and-drop attachments, double-click races, multi-window concurrency).
- **Windows DPI & multi-monitor visual rendering** at `100%`, `125%`, and `150%` scaling (including RTL alignment, `SubscriberProfileWindow` 6-col KPI wrapping, `FlexibleReportBuilderWindow` `ClearFiltersButton` icon contrast, and raw Unicode emoji vs vector rendering).
- **Microsoft Word & Microsoft Excel desktop visual rendering** (automated checks verify `OpenXmlValidator == 0` XML validity only, not Word/Excel live pagination, print margins, font fallback, or formula recalculation UX).
- **Physical printer / Windows Print Spooler output** (`FlowDocument` RTL printing, paper size, margins, and multi-page headers/footers).
- **Inno Setup 6 interactive GUI installer & in-place upgrade** (`v1.0.0` / `v1.3.0` → `v2.0.0`, Arabic wizard text, Restart Manager prompts, and post-uninstall `%LocalAppData%\CustomerIssuesManager` retention check).
- **External `../cust_test5/` legacy reference** (strictly read-only and outside `cust_c` audit scope).

### 4.2 High-Priority Test-Coverage Gaps (Blueprint for Phase 3 Test-First Reproductions)
- **Zero automated tests currently cover:** `AUD-003` (drive-root `NormalizeDirectory(@"C:\")`), `AUD-004` (`IsPathFullyQualified`), `AUD-007` (non-numeric legacy `LastMeterReading`), `AUD-009` (`CustomAttachmentsFolder` overlapping `DataRootPath` on full ZIP restore), `AUD-010` (`UpdateCaseAsync` partial commit via `ResolveOrCreateCustomerForCaseAsync`), `AUD-011` (clock-skew ongoing `CaseMeterFault` read), `AUD-012` (read-only directory WAL-flagged `.db` backup validation), `AUD-013` (invalid `LoadSettingsFromJsonAsync` values & non-Admin export), `AUD-014` (`v1$PBKDF2-SHA256$` log redaction), `AUD-015` (backdated `ReceivedDate` quick-filter chip count), `AUD-016` (clearing `PerformedByEmployeeId` to `null` + `originalStoredValue` on Sprint 36–37 edits), `AUD-017` (`DebtAmount` in Flexible Report catalog), `AUD-018` (`WordTemplateService` partial failure retry), `AUD-019` (in-memory `IsDeleted=true` correspondences in PDF/Word/Dossier), `AUD-020` (`COUNTIF` wildcard labels), `AUD-021` (`ActiveCasesUnknownAge` Excel/PDF), `AUD-022` (`DeleteCustomerAsync` `RowVersion` bump), and `AUD-030` (`CaseDetailWindow.SaveButton_Click` Tab 6 edits).
- **STA WPF Instantiation Coverage:** `8 / 37` windows/dialogs (`AllCasesWindow`, `CaseDetailWindow`, `ExcelImportWindow`, `FlexibleReportBuilderWindow`, `MainWindow`, `ManageLookupsWindow`, `MonthlyReportDialog`, `SubscriberProfileWindow`) and `8 / 12` UserControls are currently instantiated on STA in tests (`29` windows/dialogs — including `SettingsWindow`, `DashboardWindow`, `RecycleBinWindow`, `LoginWindow`, `CustomersWindow`, `AdvancedSearchWindow`, `AuditLogWindow`, `DiagnosticWindow`, `ManageCategoriesWindow`, `ManageEmployeesWindow`, `MyWorkWindow`, `PendingCorrespondencesWindow`, `PrintPreviewWindow`, `GenerateWordLetterDialog`, `MoveAttachmentDialog`, `CorrespondenceDialog`, and the 4 progress dialogs — plus `CaseMeterFaultsPanel`, `CaseReadingErrorPanel`, and `LookupListEditorControl` have no direct STA tests).
- **Parallel Test Hazard:** `FileManagerServiceTests.cs:148-165` mutates process-wide `Environment.CurrentDirectory` without joining `RealAppDiValidationCollection`; isolate or serialize if flakiness appears.

### 4.3 Non-Bug Sprint 40 Packaging Tasks & Phase 4 / 5 / 6 Cross-References
- **Sprint 40 Packaging Tasks (NOT bugs):** Bump `1.3.0` → `2.0.0` in `CustomerIssuesManager.Core.csproj`, `CustomerIssuesManager.csproj`, `app.manifest`, `packaging/installer.iss:18`, `packaging/build-release.ps1:18`, `scripts/build-user-guide.ps1:18`, and `scripts/postprocess_docx_rtl.py:840`; decide whether `packaging/installer.iss:29` `AppNameArabic` stays `"نظام إدارة مشاكل العملاء"` or aligns to `ADR-01` «شكاوى»; consider failing/warning if versioned User Guide PDF is missing in `build-release.ps1:372` and cleaning stale renamed DLLs via `[InstallDelete]` if needed.
- **Phase 4 (Batch C — Cleanup, No Behavior Change):** Oversized code-behind split candidates (`MainWindow.xaml.cs` `5,724`L, `CaseDetailWindow.xaml.cs` `3,462`L, `SettingsWindow.xaml.cs` `2,198`L, `DashboardWindow.xaml.cs` `1,892`L); unused `CustomerIssuesManager/ss.ico`; unused `AttachmentModeDialog.defaultIsCopy`; direct `Clipboard.SetText` sites (`AuditLogDetailsDialog`, `GenerateWordLetterDialog`); full-`Case` entity loads for `.Count()`/pickers (`DiagnosticWindow:200`, `MoveAttachmentDialog:96`); `ManageCategoriesWindow.xaml:261` missing `ColorCodeToBrushConverter`; `DiagnosticWindow.xaml.cs:281` `app-` vs `app_` fallback; `SplashScreen.xaml` static `"1.0.1"` fallback.
- **Phase 5 (Batch D — UI Simplification & Print/Reports Menu):** Duplicated report/export buttons across `MainWindow`/`DashboardWindow`/`AllCasesWindow`; `FlexibleReportBuilderWindow.xaml:369` white icon on light `ClearFiltersButton`; `SubscriberProfileWindow.xaml:140` non-wrapping 6-col KPI text; `RecycleBinWindow.xaml:52` destructive `EmptyRecycleBinButton` styled amber instead of red; `LoginWindow` red close-hover; raw Unicode emojis vs vector `StreamGeometry` icons & hardcoded numeric `FontSize` literals across legacy dialogs (`LoadingService.cs`, `NotificationService.cs`, dialogs).
- **Phase 6 (Batch E — Outputs, Print, Export & Reports Matrix):** Full `v2.0` field parity across Single-Case Word, Dossier ZIP, Print/PDF, Quick Summary, Word Templates, and Excel Import (`AUD-025`), plus `ActiveCasesUnknownAge` (`AUD-021`), `COUNTIF` wildcards (`AUD-020`), `DebtAmount` in Flexible Catalog (`AUD-017`), and `ADR-01` header/date alignment (`AUD-006`).
