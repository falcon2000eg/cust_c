# Sprint 30C Performance Benchmark Report (`test-baseline-20k`)

**Branch:** `perf/benchmark-and-optimization`  
**Governance:** `ADR-07` (Measured Performance Only) · `MASTER_IMPROVEMENT_PLAN.md` §3 (`30C`), §4 (`T19`, `T20`, `T22`, `T28`), §5 (`test-baseline-20k`)  
**Date:** 2026-12-31

---

## 1. Test Environment & Deterministic Dataset (`test-baseline-20k`)

| Parameter | Value |
| :--- | :--- |
| **Runtime / SDK** | `.NET 10.0.16` (`net10.0-windows`, Release build) |
| **ORM / Database** | `EF Core 10.0.16` · `Microsoft.Data.Sqlite` (WAL mode, `PRAGMA synchronous = NORMAL`) |
| **OS / Hardware** | `Microsoft Windows NT 10.0.26300.0`, 4 logical CPUs |
| **Deterministic Generator** | `CustomerIssuesManager.Core.Tests/Performance/TestBaseline20kGenerator.cs` (`Random(30_2026)`, isolated `%TEMP%` DB) |
| **Dataset Composition** | **20,000** active complaints (+50 soft-deleted) · **40,000** active correspondences (+100 soft-deleted) · 500 canonical customers · 8 employees (7 active, 1 inactive) · 12 categories (11 active, 1 archived) · 6 years (`2021–2026`) · canonical (`01/09/15/15/01/01/00`), legacy, and duplicate subscriber numbers · rich Arabic diversity (`أ/إ/آ/ا`, `ة/ه`, `ي/ى`, Arabic-Indic & Latin digits) · formula-injection edge rows (`=`, `+`, `-`, `@`, `\t`, `\r`) |
| **SQLite File Size** | `41.17 MB` (BEFORE, 17 migrations) → `73.14 MB` (AFTER, 18 migrations including persisted `NormalizedSearchText` columns & indexes) |
| **Measurement Protocol** | **Cold:** `SqliteConnection.ClearAllPools()`, fresh `AppDbContext`, full GC baseline before `GC.GetTotalAllocatedBytes(precise: true)`. **Warm:** median of 2–5 consecutive runs with warm SQLite pool. |
| **On-Demand CLI (`T28`)** | `$env:CUST_C_RUN_BENCHMARKS='1'; dotnet test CustomerIssuesManager.Core.Tests/CustomerIssuesManager.Core.Tests.csproj -c Release --filter "Category=Benchmark"` |

---

## 2. Before vs. After Benchmark Results (`test-baseline-20k`)

Every scenario returned **100% identical logical result counts and IDs** before and after optimization (`rows=20,000`, `active=10,057`, `urgent=3,045`, `month=600`, Arabic search `3,095`, 40k correspondence search `36`, sidebar full-text `7,301`, multi-criteria filter `151`, CSV `13,709 KB`).

| Scenario | Cold BEFORE (ms) | Cold AFTER (ms) | Cold Delta | Warm BEFORE (ms) | Warm AFTER (ms) | Warm Delta | Cold Alloc BEFORE (MB) | Cold Alloc AFTER (MB) | Alloc Delta |
| :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| **1a. List Load — Legacy `GetAllCasesAsync` + Chip Counts** | 2,298.7 | 1,289.7 | **-43.9% (1.8×)** | 1,115.3 | 710.7 | **-36.3% (1.6×)** | 127.80 | 52.63 | **-58.8%** |
| **1a-opt. List Load — `MainWindow` `CaseListItem` Projection + SQL Chip Counts** | 2,298.7 *(vs 1a)* | **816.7** | **-64.5% (2.8×)** | 1,115.3 *(vs 1a)* | **475.5** | **-57.4% (2.3×)** | 127.80 *(vs 1a)* | **32.54** | **-74.5%** |
| **1a-sql. Standalone SQL Quick Filter Chip Counts (20k rows)** | — | **60.8** | *(SQL-only)* | — | **54.1** | *(SQL-only)* | — | **0.08** | *(near-zero)* |
| **1b. Active Cases Load — `GetActiveCasesAsync` (10,057 rows)** | 741.0 | 384.7 | **-48.1% (1.9×)** | 628.3 | 401.3 | **-36.1% (1.6×)** | 59.95 | 24.92 | **-58.4%** |
| **1b-opt. Active Cases Load — `GetActiveCaseListItemsAsync` (10,057 rows)** | 741.0 *(vs 1b)* | **347.2** | **-53.1% (2.1×)** | 628.3 *(vs 1b)* | **333.8** | **-46.9% (1.9×)** | 59.95 *(vs 1b)* | **20.94** | **-65.1%** |
| **2a. DB Arabic Search (`SearchCasesAsync`: `'ابراهيم'`, 3,095 matches)** | 939.6 | **515.7** | **-45.1% (1.8×)** | 657.1 | **464.9** | **-29.2% (1.4×)** | 102.00 | **14.19** | **-86.1%** |
| **2b. 40k Correspondences Search (`Comprehensive`: normalized Arabic, 36 matches)** | 801.9 | **301.5** | **-62.4% (2.7×)** | 650.8 | **193.4** | **-70.3% (3.4×)** | 116.06 | **0.80** *(0.26 Warm)* | **-99.3% (-99.8% Warm)** |
| **2c. Comprehensive All-Fields + 40k Correspondences Search (36 matches)** | 977.4 | **294.3** | **-69.9% (3.3×)** | 974.7 | **277.2** | **-71.6% (3.5×)** | 195.80 | **1.29** *(0.50 Warm)* | **-99.3% (-99.7% Warm)** |
| **2d. Sidebar Quick Search + Full-Text (20k `CaseListItem`, 7,301 matches)** | 220.1 | **46.7** | **-78.8% (4.7×)** | 200.9 | **33.4** | **-83.4% (6.0×)** | 77.36 | **18.05** | **-76.7%** |
| **3. Multi-Criteria Filter + Monthly Grouping Sort (20k rows, 151 matches)** | 22.3 | **3.9** | **-82.5% (5.7×)** | 21.9 | **1.7** | **-92.2% (12.9×)** | 2.30 | **0.02** | **-99.1%** |
| **4a. Export 20,000 Rows to CSV** | 694.2 | **387.5** | **-44.2% (1.8×)** | 284.5 | **168.8** | **-40.7% (1.7×)** | 72.90 | **26.76** | **-63.3%** |
| **4b. Export 20,000 Rows to Excel KPI Workbook (`.xlsx`)** | 7,886.5 | **1,495.6** | **-81.0% (5.3×)** | 7,262.2 | **1,024.1** | **-85.9% (7.1×)** | 1,232.94 | **127.51** *(119.75 Warm)* | **-89.7% (-90.2% Warm)** |
| **4c. Export 20,000 Rows to Standard Excel (`.xlsx`)** | 6,294.6 | **989.2** | **-84.3% (6.4×)** | 6,142.3 | **1,034.1** | **-83.2% (5.9×)** | 1,208.73 | **119.81** | **-90.1%** |
| **5. Startup Total (Core DB/Auth + Splash Delay)** | 1,365.1 *(165.1 + 1,200)* | **107.2** *(107.2 + 0)* | **-92.1% (12.7×)** | 1,273.8 *(73.8 + 1,200)* | **75.5** *(75.5 + 0)* | **-94.1% (16.9×)** | 6.46 | 6.73 | ~neutral (+0.27 MB) |

---

## 3. `ADR-07` Engineering Decisions per Candidate

| Candidate | Decision | Measurement Evidence & Engineering Rationale |
| :--- | :---: | :--- |
| **1. Lightweight Projection DTO (`CaseListItem`) + Lookup Hydration** | **Implemented** | BEFORE `GetAllCasesAsync` hydrated 6 full entities per row (5-way SQL JOIN = 120k entity objects, `2,298.7 ms` Cold, `127.80 MB`). Introducing `CaseListItem` + zero-JOIN lookup dictionaries (`IssueCategories` / `Employees`) cut `MainWindow` list load to `816.7 ms` Cold / `475.5 ms` Warm and `32.54 MB` (**-74.5% memory**), while preserving full `Case` loading strictly on selection/edit/export paths and maintaining `VirtualizingStackPanel` (`Recycling`) and Dirty Flag guards. |
| **2. SQL-Level Quick Filter Chip Counts** | **Implemented** | Replaced 3 full in-memory LINQ scans with a single SQLite conditional-aggregation query (`CaseStatisticsService.GetQuickFilterChipCountsAsync`) running in `54.1–60.8 ms` with `0.08 MB` allocated and 100% parity with `CaseListFilterViewModel.ComputeQuickFilterChipCounts`. |
| **3. Arabic Search & 40k Correspondences — Persisted Normalized Columns + `SQL JOIN` (Migration #18) vs `FTS5`** | **Implemented (Migration #18)**; **`FTS5` Skipped** | BEFORE correspondence search allocated `116–195.8 MB` and took `802–977 ms` across 40 batched `IN` queries and 200k client normalizations. Adding nullable `NormalizedSearchText` + indexed `NormalizedSubscriberDigits` + `(IsDeleted, Status, CreatedDate)` index (EF Core 10 Migration #18, automatic `AppDbContext.SaveChanges` sync, batched idempotent C# backfill in `DatabaseMigrationService`, and NULL-row fallback) + SQL `EXISTS` semi-join slashed 40k correspondence search to `193–301 ms` and **`0.26–1.29 MB` (-99.3% to -99.8% RAM)**. **Why `FTS5` was intentionally skipped:** `FTS5` `unicode61` breaks mid-word Arabic substring parity (`"حمد"` → `"أحمد"`/`"محمد"`), `trigram` fails 1–2 char queries and adds trigger/index-desync/maintenance risk, whereas persisted `NormalizedSearchText` guarantees **100% `T22` substring parity** with zero custom SQLite triggers. *(Known trade-off: DB file size increased from `41.17 MB` to `73.14 MB` on 20k/40k rows to store pre-normalized text.)* |
| **4. Streaming Export Above `StreamingExportThresholdRows = 10_000`** | **Implemented** | BEFORE 20k Excel KPI export took `7,886.5 ms` and allocated **`1,232.94 MB`** via ClosedXML DOM. Using already-installed `DocumentFormat.OpenXml` (`3.1.1`, MIT — zero new NuGet packages) with `OpenXmlWriter` SAX streaming + reusable attribute/prototype buffers slashed 20k KPI Excel to **`1,495.6 ms` Cold / `1,024.1 ms` Warm** and **`119.75–127.51 MB` (-90.2% RAM)** while passing `OpenXmlValidator` (0 schema errors), `ClosedXML` reload, RTL/AutoFilter/frozen-header, live KPI formulas, and full Formula-Injection protection (`quotePrefix="1"` + `@`). Low-allocation streaming CSV reduced allocations by **-63.3%** with byte-identical output (`13,709 KB`). |
| **5. Evaluate `1.2s` Startup Delay (`App.xaml.cs:552`)** | **Implemented (Removed)** | Code audit + BEFORE benchmark (`165.1 ms` Cold core startup vs `1,200 ms` dead `Task.Delay(1200)`) proved the delay was purely artificial (88% of cold startup). Removing it and closing `SplashScreen` inside `ShowAuthFlowAsync` (while `ShutdownMode.OnExplicitShutdown` is active) eliminates `1.2s` on every launch with zero shutdown race or blank-screen gap. |
| **6. Multi-Criteria Sidebar Filter & Monthly Grouping** | **Implemented (Filter-Before-Sort + Compiled Context)** | Pre-compiling `CaseFilterHelper.CompiledSearchContext` once per filter pass (eliminating ~200k redundant query normalizations) and filtering before sorting reduced sidebar full-text search from `220.1 ms` (`77.36 MB`) → `46.7 ms` (`18.05 MB`) and multi-criteria filter + sort from `22.3 ms` → **`1.7 ms` Warm (`0.02 MB`)**. |

---

## 4. Automated Parity & Gate Verification Summary

- **`T19` (Migrations & Upgrade Integrity):** Existing 17 EF Core migrations untouched. Migration #18 (`20261231194832_AddNormalizedSearchColumnsAndIndexes`, EF Core `10.0.16`) verified via real isolated upgrade from Migration #17 (`20261231095806_AddPersistentLoginLockout`) with mandatory pre-migration backup, exact pre/post row counts across all tables, 100% batched backfill completion (including soft-deleted rows), `PRAGMA integrity_check == "ok"`, zero FK violations, zero `PendingModelChangesWarning`, and intact `SequenceCounters`/`AuditLogs`.
- **`T22` / `T25` (Query & Export Parity):** Automated parity suite (`Sprint30CPerformanceOptimizationTests.cs`) verifies 100% ID-for-ID parity across `CaseListItem` projections, SQL quick filter chip counts, Arabic & 40k correspondence search (including NULL-fallback legacy rows and soft-delete exclusions), `OpenXmlValidator` (0 schema errors) + `ClosedXML` reload on 10,050-row streamed KPI & standard `.xlsx` workbooks, Formula-Injection protection across both sheets & RFC-4180 CSV (`=`, `+`, `-`, `@`, `\t`, `\r`), and cancellation `.tmp` cleanup.
- **`T20` (Build, Consecutive Test Runs & DI Isolation):** Verified via `dotnet build CustomerIssuesManager.sln -c Release` (0 warnings, 0 errors), consecutive full `dotnet test CustomerIssuesManager.sln -c Release` runs with `%LocalAppData%\CustomerIssuesManager` untouched, WPF-free `CustomerIssuesManager.Core`, and real `App.ConfigureServices` DI validation (`ValidateScopes = true, ValidateOnBuild = true`).
