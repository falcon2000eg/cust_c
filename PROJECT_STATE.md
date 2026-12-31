# PROJECT_STATE.md — CustomerIssuesManager (`cust_c`)

**Last Updated:** 2026-12-31  
**Active Branch:** `main` (clean, post-Sprint 27C merge & `v1.0.0` release)  
**Current Milestone:** **`v1.0.0` Released** — Ready for `v1.1` Track (Sprint 28+)  
**Build & Test Baseline:** `dotnet build CustomerIssuesManager.sln -c Release` → **0 errors, 0 warnings** | `dotnet test CustomerIssuesManager.sln -c Release` → **328/328 passing** (verified 2 consecutive runs, zero `%LocalAppData%\CustomerIssuesManager\` side effects)

---

## 1. Workspace & Environment

- **Solution Path:** `C:\Projects\cust_c\CustomerIssuesManager.sln`
- **Projects (all `net10.0-windows`, `v1.0.0`):**
  - `CustomerIssuesManager` (WPF Desktop UI, `ApplicationIcon`: `Assets\app.ico`)
  - `CustomerIssuesManager.Core` (Models, EF Core 10, SQLite, Services, Migrations)
  - `CustomerIssuesManager.Core.Tests` (xUnit test suite with `TestPathIsolationInitializer`)
- **Read-Only Legacy Reference:** `C:\Projects\cust_test5\` (protected with `attrib +R`, git remote removed — **NEVER** edit or commit)
- **Local Tooling:** `.NET SDK 10.0.405` (and `11.0.101`), `dotnet-ef 10.0.16`, `Inno Setup 6.7.3` (`ISCC.exe` with `Languages\Arabic.isl`)
- **CI Workflow:** `.github/workflows/dotnet-desktop.yml` (`dotnet-version: 10.0.x`)
- **Development Workflow:** Antigravity IDE (`Neon High`, `Request Review` mode) + strict sequential merge discipline (`main` must stay green before starting the next sprint)

---

## 2. Technology Stack & Approved Packages

- **Runtime & Framework:** `.NET 10 (LTS)` (`net10.0-windows`), WPF
- **Data Access:** `EF Core 10.0.16` (`Microsoft.EntityFrameworkCore.Sqlite`, `Microsoft.EntityFrameworkCore.Design`, `Microsoft.Data.Sqlite 10.0.16`)
- **DI:** `Microsoft.Extensions.DependencyInjection` & `Abstractions` (`10.0.16`)
- **Documents & Exports:**
  - `ClosedXML` (`0.105.1`, MIT) — Excel `.xlsx` export (21 columns, formula-injection guard)
  - `CsvHelper` (`30.0.1`) — CSV export
  - `QuestPDF` (`2026.9.2`, Community License) — RTL Arabic PDF reports using bundled Cairo TTF fonts (`Assets\Fonts\Cairo-Regular.ttf`, `Cairo-Bold.ttf`, `OFL.txt`)
  - Native WPF `FlowDocument` + `PrintDialog` — RTL Arabic printing
- **Testing (Test Project Only):** `Microsoft.NET.Test.Sdk` (`17.11.1`), `xunit` (`2.9.2`), `xunit.runner.visualstudio` (`2.8.2`)

---

## 3. Database, Migrations & Runtime Storage Architecture

- **Total EF Core Migrations:** **16** (all verified under EF Core 10; `dotnet ef migrations has-pending-model-changes` reports zero diffs)
- **Startup Lifecycle:** `DatabaseMigrationService` performs mandatory pre-migration backup (`SqliteConnection.BackupDatabase`) before `MigrateAsync()`.
- **ProductVersion Policy:**
  - `DatabaseMigrationService.EfCoreProductVersion` = `"10.0.16"` (used for EF Core 10 runtime history rows).
  - Existing 16 migration files (`Migrations/*.cs`, `*.Designer.cs`) and `AppDbContextModelSnapshot.cs` remain **strictly untouched** (`"8.0.0"` historical metadata preserved).
  - Never edit existing migrations; every future schema change must be a new EF Core migration with nullable columns or safe defaults.
- **Storage Modes (`DatabasePathResolver` — Single Source of Truth):**
  - **Standard Mode (Default):** Data Root = `%LocalAppData%\CustomerIssuesManager\` (`CustomerIssues.db`, `Attachments\`, `Backups\`, `Logs\`, `settings.json`). Safe to run from read-only install folders (`C:\Program Files\CustomerIssuesManager\`).
  - **Portable Mode:** Enabled when `portable.mode` exists next to `CustomerIssuesManager.exe` → Data Root = `AppContext.BaseDirectory`.
  - **Bundled Read-Only Assets:** Cairo TTF fonts always resolve from `AppContext.BaseDirectory\Assets\Fonts\`.
  - **First-Run Legacy Migration (`LegacyDataMigrationService`):** In Standard Mode, performs a non-destructive, WAL-safe, read-only-source-safe 2-stage copy from `AppContext.BaseDirectory` → `%LocalAppData%\CustomerIssuesManager\` with mandatory `PRAGMA integrity_check == "ok"`, path normalization for legacy default entries in `settings.json`, strict idempotency, and **never** auto-deletes original legacy files.
  - **Test Isolation:** `TestPathIsolationInitializer` + `AsyncLocal` `DatabasePathResolver.UseTestPathOverrides(...)` guarantee zero touches to real `%LocalAppData%\CustomerIssuesManager\`.

---

## 4. Packaging & `v1.0.0` Release Artifacts

- **Version Metadata:** `Version=1.0.0`, `AssemblyVersion=1.0.0.0`, `FileVersion=1.0.0.0`, `InformationalVersion=1.0.0` (`IncludeSourceRevisionInInformationalVersion=false`), multi-resolution `CustomerIssuesManager\Assets\app.ico` (`16`, `32`, `48`, `256`).
- **Publish Format:** `win-x64` Self-Contained Folder (`--self-contained true`, `PublishSingleFile=false`) via `packaging/build-release.ps1` with fail-fast sanity checks (`CustomerIssuesManager.exe`, Cairo fonts, `e_sqlite3.dll`, `questpdf_skia.dll`, `questpdf_qpdf.dll`, and zero `.db*`/`.pdb`/`settings.json`/`portable.mode`/runtime dirs).
- **Installer (`packaging/installer.iss`, UTF-8 BOM):**
  - Permanent fixed `AppId`: `{{A7F3C91E-4B28-4D6A-9E12-8C5F1B3D7A04}}` (**NEVER** change across future versions).
  - Arabic (`Arabic.isl`) + English (`Default.isl`), `CloseApplications=yes`, excludes `portable.mode`, and **never** deletes `%LocalAppData%\CustomerIssuesManager\` on upgrade or uninstall.
- **Distribution Outputs (local ignored `artifacts/` & GitHub Release `v1.0.0`):**
  - `CustomerIssuesManager-v1.0.0-win-x64-Setup.exe`
  - `CustomerIssuesManager-v1.0.0-win-x64-portable.zip` (includes root `portable.mode`)
  - `SHA256SUMS.txt`
- **Release Docs:** `CHANGELOG.md` and `RELEASE_GUIDE.md` at repo root.

---

## 5. Locked Architectural & Repository Rules

- **UI Language:** Clear Egyptian Arabic for all user-facing strings, dialogs, and notifications (RTL layout).
- **SubscriberNumber Convention:** Canonical 7 two-digit groups joined by slashes (`01/09/15/15/01/01/00`, 14 digits) stored in one column via `SubscriberNumberFormatter`. Never invent meanings/labels for the 7 groups; legacy non-conforming rows open verbatim and remain saveable if unmodified; duplicates trigger a non-blocking Egyptian Arabic warning.
- **SQLite Safety:** Always use SQLite Backup API (`SqliteConnection.BackupDatabase`) and `SqliteConnection.ClearAllPools()` where required; preserve `AuditLogs.CaseId` nullable with `DeleteBehavior.SetNull`.
- **Git Hygiene:** NEVER stage or commit `*.db`, `*.db-wal`, `*.db-shm`, `Backups/`, `Attachments/`, `Logs/`, `settings.json`, `portable.mode`, `artifacts/`, or stray log files. Do NOT touch `.github/workflows/` unless explicitly authorized for a specific sprint.

---

## 6. Completed Release History (Merged into `main`)

- **Phases 0–4 & Sprints 1–24:** Core CRUD, `SubscriberNumber`, managed attachments + ZIP backups, correspondence editing/reply fields/pending replies, backup/restore, Excel/CSV/PDF/FlowDocument printing, priority, responsible employee, PBKDF2 auth & RBAC, performance indexes, `DbContextLease` concurrency hardening, case numbering & monthly view, productivity pack, CI & P0 dialog-hang fixes.
- **Sprint 25 (`feature/recycle-bin-and-sequence-safety`) — Merged:** Migration #15 (`AddSoftDeleteAndSequenceCounters`), soft-delete global query filters + `RecycleBinWindow`, atomic `SequenceCounters`, backup restore previews + `Archived_Restore_*` archiving. (306/306 tests)
- **Sprint 26 (`feature/customers-search-and-exports`) — Merged:** Migration #16 (`AddCustomersRegistryAndReplyTracking`), `CustomersWindow` & `SubscriberProfileWindow`, case aging filters & expanded search, correspondence expected-reply tracking, dashboard drill-downs, non-blocking cancellable 21-column exports. (313/313 tests)
- **Sprint 27A (`chore/upgrade-net10-ef10`) — Merged:** Isolated upgrade to `.NET 10 (LTS)` + `EF Core 10.0.16`, CI `10.0.x`, `EfCoreProductVersion` alignment + upgrade-gate tests. (314/314 tests)
- **Sprint 27B (`feature/appdata-and-portable-mode`) — Merged:** `%LocalAppData%\CustomerIssuesManager\` default storage, `portable.mode` support, WAL-safe non-destructive `LegacyDataMigrationService`, read-only install safety (`SingleInstanceGuard`, `StartupEnvironmentValidator`, crash loggers), Settings/Diagnostics storage panels, and assembly-level test isolation. (323/323 tests)
- **Sprint 27C (`release/v1.0.0-packaging`) — Merged & Tagged `v1.0.0`:** v1.0.0 metadata, multi-resolution `Assets\app.ico`, `packaging/build-release.ps1`, `packaging/installer.iss`, Portable ZIP + Setup EXE + `SHA256SUMS.txt`, `CHANGELOG.md`, `RELEASE_GUIDE.md`, and packaging verification tests. (**328/328 tests**)

---

## 7. Next Track (`v1.1` Roadmap — Sprint 28+)

- Continue feature & polish roadmap tracked in `MASTER_IMPROVEMENT_PLAN.md` (strict sequential feature branches off `main`, preserving the fixed Inno Setup `AppId`, `v1.0.0` `%LocalAppData%` / `portable.mode` contract, and zero regressions across the 328+ test suite).