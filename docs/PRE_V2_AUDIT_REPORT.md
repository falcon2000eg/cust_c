# Pre-v2.0 Stabilization — Deep Code & Bug Audit Report (`docs/PRE_V2_AUDIT_REPORT.md`)

> **Status:** **SEEDED IN SUB-PASS A1** (Skeleton + 2 already-reproduced baseline findings). Full line-by-line audit findings will be populated during **Sub-Passes A2 (Core)**, **A3 (WPF)**, and **A4 (Tests, Packaging, Scripts + Second Pass)**.  
> **Branch:** `stabilize/pre-v2.0-review` · **Baseline Commit:** `f8d9a239574be683bf8fda3b8a545b1d235e6021` · **Code Mutability:** Read-only (no code edited during Batch A).

---

## 1. Executive Summary & Audit Progress

| Sub-Pass | Scope | Files | Status | Findings Logged |
| :---: | :--- | :---: | :---: | :---: |
| **A1** | Inventory & Baseline Checkpoint | 365 (manifest + baseline) | **Done** | 2 (`AUD-001`, `AUD-002`) |
| **A2** | Deep Audit — `CustomerIssuesManager.Core` | 174 | Pending | — |
| **A3** | Deep Audit — `CustomerIssuesManager` (WPF) | 138 | Pending | — |
| **A4** | Deep Audit — Tests, `packaging/`, `scripts/` + Second Pass | 53 | Pending | — |

### Severity & Classification Tally (Live)
- **Confirmed Bugs (`Critical` / `High` / `Medium` / `Low`):** `2` (`0` Critical · `2` High · `0` Medium · `0` Low)
- **Latent / Edge-Case Risks:** `0` *(+ 1 tracked sibling audit target under `AUD-002` for A3)*
- **Design & Code-Quality Debt (Batch C candidates):** `0` *(to be populated in A2–A4)*

---

## 2. Top 10 Highest-Risk Findings (Ranked)

| Rank | ID | Severity | Classification | Location | Summary |
| :-: | :---: | :---: | :--- | :--- | :--- |
| 1 | **`AUD-001`** | **High** | Confirmed Bug | `CustomerIssuesManager.Core/Services/BackupService.cs:3069` | `sourceConnection.BackupDatabase(destinationConnection)` intermittently throws `SQLite Error 5: 'database is locked'` under concurrent/recent SQLite activity (no busy timeout / retry loop around online backup). |
| 2 | **`AUD-002`** | **High** | Confirmed Bug | `CustomerIssuesManager.Core.Tests/Sprint30CPerformanceOptimizationTests.cs:648` *(+ A3 sibling audit of 3 Progress dialogs)* | Unguarded `Progress<ExportProgressInfo>` ThreadPool callback races with `using var cts` disposal, throwing unhandled `ObjectDisposedException` on a ThreadPool thread and crashing `testhost.exe`. |
| 3–10 | *Pending* | — | — | — | *To be ranked after completing Sub-Passes A2, A3, and A4.* |

---

## 3. Detailed Findings (Three-Way Classification)

### 3.1 Confirmed Bugs

#### `AUD-001` — Intermittent `SQLite Error 5: 'database is locked'` during Atomic SQLite Backup
- **Severity:** `High` (Data-safety / reliability & CI determinism)
- **Location:** `CustomerIssuesManager.Core/Services/BackupService.cs:3047-3073` (failure thrown at line `3069`: `sourceConnection.BackupDatabase(destinationConnection);`)
- **Reproduced In:** Baseline Test Run 2 — `Sprint28ABackupSafetyAndLockoutTests.AtomicDbBackup_FailureCleansUpTmpAndPreservesLastValidBackupIntact` (`CustomerIssuesManager.Core.Tests/Sprint28ABackupSafetyAndLockoutTests.cs:154-171`).
- **Observed Failure:** `Microsoft.Data.Sqlite.SqliteException : SQLite Error 5: 'database is locked'.` at `BackupService.cs:3069` while creating the initial valid baseline backup immediately after writing a case.
- **Root Cause Analysis:**
  1. `sourceConnectionString` (`BackupService.cs:3047-3052`) and `destinationConnectionString` (`3054-3059`) are opened with `Pooling = false` and **no explicit `DefaultTimeout` / `PRAGMA busy_timeout`**.
  2. Furthermore, `Microsoft.Data.Sqlite`'s `SqliteConnection.BackupDatabase(...)` executes `sqlite3_backup_step(-1)` in a single call and does not automatically retry when SQLite returns `SQLITE_BUSY` / `SQLITE_LOCKED` (for example during transient WAL checkpointing, concurrent background reads/writes, or adjacent pool clearing in tests).
  3. Because the atomic backup helper does not retry transient `SQLITE_BUSY`/`SQLITE_LOCKED` errors (with bounded backoff + cancellation support) nor coordinate with `CaseDatabaseLocks` for the same DB path, legitimate backups can spuriously fail with `SQLite Error 5`.
- **Impact:** Can cause spurious automatic startup/exit/manual `.db` or `.zip` backup failures in production whenever another operation briefly holds a SQLite lock, and causes flaky Release test runs.
- **Recommended Fix Direction (for Batch B, pending approval):**
  - Apply explicit `DefaultTimeout` / `PRAGMA busy_timeout` on the source/destination backup connections, coordinate with `CaseDatabaseLocks` when appropriate, and wrap `sourceConnection.BackupDatabase(destinationConnection)` in a bounded retry helper specifically for transient `SQLITE_BUSY` (5) / `SQLITE_LOCKED` (6) while preserving immediate failure on corrupt DB headers (`SQLITE_NOTADB` = 26) and preserving `.tmp` cleanup.
  - Add a deterministic regression test proving backup succeeds cleanly under concurrent reader/writer pressure while still failing cleanly and deleting `.tmp` on corrupt databases.

---

#### `AUD-002` — Process Crash (`testhost.exe`) from `Progress<T>` ThreadPool Callback Racing with `CancellationTokenSource.Dispose()`
- **Severity:** `High` (Test host crash; potential UI/background crash pattern if replicated in app code)
- **Location:** `CustomerIssuesManager.Core.Tests/Sprint30CPerformanceOptimizationTests.cs:643-655` (crash originates at line `648`: `cts.Cancel();` inside `new Progress<ExportProgressInfo>(...)`)
- **Reproduced In:** Baseline Test Run 3 — `testhost.exe` terminated abnormally with unhandled `ObjectDisposedException` on a ThreadPool thread.
- **Root Cause Analysis:**
  1. In xUnit (where `SynchronizationContext.Current == null`), `System.Progress<T>.Report(...)` dispatches the callback asynchronously via `ThreadPool.QueueUserWorkItem`.
  2. During `ExportCasesWorkbookWithKpiAsync`, multiple progress reports (`ProcessedRows >= 250`) are queued to the ThreadPool. The first callback calls `cts.Cancel()`, the export throws `OperationCanceledException`, and the test exits the `using var cts` scope (or completes) and disposes `cts`.
  3. Already-queued ThreadPool callbacks from `Progress<ExportProgressInfo>` execute *after* `cts.Dispose()` and invoke `cts.Cancel()` without synchronization or `ObjectDisposedException` protection — throwing an unhandled exception on a ThreadPool thread that immediately crashes the entire process (`testhost.exe`).
- **Sibling Audit Note (Mandatory Check in Pass A3 — 3 WPF Progress Dialogs):**
  Preliminary A1 inspection of the 3 WPF progress dialogs identified a structurally similar pattern (`new Progress<T>(UpdateProgressUi)` + `_cts.Dispose()` in `finally`):
  - `CustomerIssuesManager/ExportProgressDialog.xaml.cs:51,69,89` — `UpdateProgressUi` checks `if (!IsLoaded || _canClose) return;` then separately reads `if (_cts.IsCancellationRequested) return;` at line `89`.
  - `CustomerIssuesManager/BackupProgressDialog.xaml.cs:51,69,84` — `UpdateProgressUi` checks `if (!IsLoaded || _canClose || _cts.IsCancellationRequested) return;` at line `84`.
  - `CustomerIssuesManager/AttachmentCopyProgressDialog.xaml.cs:51,70,85` — `UpdateProgressUi` checks `if (!IsLoaded || _canClose || _cts.IsCancellationRequested) return;` at line `85`.
  - **Why this needs deep audit in A3:** While `_canClose = true` is set before `_cts.Dispose()` on the WPF UI thread (providing partial protection via short-circuiting when constructed on a WPF `DispatcherSynchronizationContext`), any code path where a progress dialog is constructed/invoked off-UI-thread, re-entered, or where `_cts` is touched after disposal in `RequestCancellation` / `UpdateProgressUi` must be audited in A3 and hardened if any gap exists.
- **Recommended Fix Direction (for Batch B, pending approval):**
  - In `Sprint30CPerformanceOptimizationTests.cs:643-655`, replace `new Progress<ExportProgressInfo>(...)` with a synchronous `IProgress<ExportProgressInfo>` test helper (or an atomic `Interlocked.Exchange` guard around `cts.Cancel()`), ensuring zero post-disposal ThreadPool callbacks.
  - Complete the A3 audit of all 3 WPF Progress dialogs and any other `new Progress<` usages across the codebase (Second Pass in A4) before finalizing Batch B fixes.

---

### 3.2 Latent / Edge-Case Risks

*(None finalized yet — to be populated during Sub-Passes A2, A3, and A4.)*

---

### 3.3 Design & Code-Quality Debt (Batch C Candidates)

*(None finalized yet — initial A1 observations queued for verification in A2–A4:)*
- *Queued for A2/A3 check:* Duplicate `NotificationService.cs` filenames in both `CustomerIssuesManager.Core/Services/NotificationService.cs` and `CustomerIssuesManager/Services/NotificationService.cs`.
- *Queued for Batch D:* Export/print/report actions currently duplicated across `DashboardWindow`, `MainWindow`, `AllCasesWindow`, and `CaseDetailWindow`.

---

## 4. Second-Pass Sibling Audit & Batch B Approval Queue

### 4.1 Sibling Patterns Queued for Second Pass (A4)
1. **SQLite `BackupDatabase` / raw `SqliteConnection` without busy-timeout / retry** (sibling of `AUD-001`) — scan all `SqliteConnection` and `BackupDatabase` usages across `Core` and `Tests`.
2. **`Progress<T>` + `CancellationTokenSource.Dispose()` races** (sibling of `AUD-002`) — audit `ExportProgressDialog.xaml.cs`, `BackupProgressDialog.xaml.cs`, `AttachmentCopyProgressDialog.xaml.cs`, and all other `new Progress<` usages in `Core`, `WPF`, and `Tests`.

### 4.2 Approval Gate (After A4 Completes)
- [ ] Pass A2 (`Core` — 174 files) complete
- [ ] Pass A3 (`WPF` — 138 files) complete
- [ ] Pass A4 (`Tests`, `packaging/`, `scripts/` — 53 files + Second Pass) complete
- [ ] User approves Batch B fix list from finalized `docs/PRE_V2_AUDIT_REPORT.md`
