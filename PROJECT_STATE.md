# PROJECT_STATE.md — CustomerIssuesManager (`cust_c`)

**Last Updated:** 2026-12-31  
**Active Branch:** `main` (clean, post-Sprint 27A merge)  
**Current Milestone:** v1.0.0 Release Track — Gate 27A Complete, Gate 27B Next  
**Build & Test Baseline:** `dotnet build -c Release` → **0 errors, 0 warnings** | `dotnet test -c Release` → **314/314 passing** (verified 2 consecutive runs)

---

## 1. Workspace & Environment

- **Solution Path:** `C:\Projects\cust_c\CustomerIssuesManager.sln`
- **Projects:**
  - `CustomerIssuesManager` (WPF Desktop UI, `net10.0-windows`)
  - `CustomerIssuesManager.Core` (Models, EF Core 10, SQLite, Services, Migrations, `net10.0-windows`)
  - `CustomerIssuesManager.Core.Tests` (xUnit test suite, `net10.0-windows`)
- **Read-Only Legacy Reference:** `C:\Projects\cust_test5\` (protected with `attrib +R`, git remote removed — **NEVER** edit or commit)
- **Local Tooling:** `.NET SDK 10.0.405` (and `11.0.101`), `dotnet-ef 10.0.16`
- **CI Workflow:** `.github/workflows/dotnet-desktop.yml` (`dotnet-version: 10.0.x`)
- **Development Workflow:** Antigravity IDE (`Neon High`, `Request Review` mode) + strict sequential merge discipline (`main` must stay green before starting the next gate/sprint)

---

## 2. Technology Stack & Approved Packages

- **Runtime & Framework:** `.NET 10 (LTS)` (`net10.0-windows`), WPF
- **Data Access:** `EF Core 10.0.16` (`Microsoft.EntityFrameworkCore.Sqlite`, `Microsoft.EntityFrameworkCore.Design`, `Microsoft.Data.Sqlite 10.0.16`)
- **DI:** `Microsoft.Extensions.DependencyInjection` & `Abstractions` (`10.0.16`)
- **Documents & Exports:**
  - `ClosedXML` (`0.105.1`, MIT) — Excel `.xlsx` export (with formula-injection guard)
  - `CsvHelper` (`30.0.1`) — CSV export
  - `QuestPDF` (`2026.9.2`, Community License) — RTL Arabic PDF reports using bundled OFL Arabic TTF font
  - Native WPF `FlowDocument` + `PrintDialog` — RTL Arabic printing
- **Testing (Test Project Only):** `Microsoft.NET.Test.Sdk` (`17.11.1`), `xunit` (`2.9.2`), `xunit.runner.visualstudio` (`2.8.2`)

---

## 3. Database & Migrations State

- **Total EF Core Migrations:** **16** (all verified under EF Core 10)
- **Model Sync Check:** `dotnet ef migrations has-pending-model-changes` → `No changes have been made to the model since the last migration.`
- **Startup Lifecycle:** `DatabaseMigrationService` performs mandatory pre-migration backup (`SqliteConnection.BackupDatabase`) before `MigrateAsync()`.
- **ProductVersion Policy:**
  - `DatabaseMigrationService.EfCoreProductVersion` = `"10.0.16"` (used for EF Core 10 runtime history rows).
  - The 16 existing migration files (`Migrations/*.cs`, `*.Designer.cs`) and `AppDbContextModelSnapshot.cs` remain **strictly untouched** (`"8.0.0"` historical metadata preserved).
  - Never edit existing migrations; every future schema change must be a new EF Core migration with nullable columns or safe defaults.
- **Key Recent Migrations:**
  - **#15 (Sprint 25):** `AddSoftDeleteAndSequenceCounters`
  - **#16 (Sprint 26):** `AddCustomersRegistryAndReplyTracking`

---

## 4. Locked Architectural & Repository Rules

- **UI Language:** Clear Egyptian Arabic for all user-facing text, alerts, and dialogs (RTL layout).
- **SubscriberNumber Convention:** Canonical 7 two-digit groups joined by slashes (`01/09/15/15/01/01/00`, 14 digits) stored in one column via `SubscriberNumberFormatter`. Never invent meanings/labels for the 7 groups; legacy non-conforming rows open verbatim and remain saveable if unmodified; duplicates show a non-blocking Egyptian Arabic warning.
- **SQLite Safety:** Always use SQLite Backup API (`SqliteConnection.BackupDatabase`) and `SqliteConnection.ClearAllPools()` where required; never leave file locks; preserve `AuditLogs.CaseId` nullable with `DeleteBehavior.SetNull`.
- **Git Hygiene:** NEVER stage or commit `*.db`, `*.db-wal`, `*.db-shm`, `Backups/`, `Attachments/`, `Logs/`, `settings.json`, `portable.mode`, or stray log files. Do NOT touch `.github/workflows/` unless explicitly authorized for a specific gate.

---

## 5. Recently Completed Sprints (Merged into `main`)

- **Phases 0–4 & Sprints 1–24:** Completed and merged (core CRUD, `SubscriberNumber`, managed attachments + ZIP backups, correspondence editing/reply fields/pending replies, backup/restore, Excel/CSV/PDF/FlowDocument printing, priority, responsible employee, PBKDF2 auth & RBAC, performance indexes, `DbContextLease` concurrency hardening, case numbering & monthly view, productivity pack, CI & P0 dialog-hang fixes).
- **Sprint 25 (`feature/recycle-bin-and-sequence-safety`) — Merged:**
  - Migration #15 (`AddSoftDeleteAndSequenceCounters`), soft-delete global query filters + `RecycleBinWindow`, atomic `SequenceCounters`, backup restore previews + `Archived_Restore_*` folder archiving. (306/306 tests)
- **Sprint 26 (`feature/customers-search-and-exports`) — Merged:**
  - Migration #16 (`AddCustomersRegistryAndReplyTracking`), `CustomersWindow` & `SubscriberProfileWindow`, case aging filters & expanded search, correspondence expected-reply tracking, dashboard drill-downs, non-blocking cancellable 21-column exports. (313/313 tests)
- **Sprint 27A (`chore/upgrade-net10-ef10`) — Merged:**
  - Isolated platform upgrade gate to `.NET 10 (LTS)` (`net10.0-windows`) and `EF Core 10.0.16`.
  - Updated `.github/workflows/dotnet-desktop.yml` to `10.0.x`.
  - Aligned `DatabaseMigrationService.EfCoreProductVersion` (`"10.0.16"`) and runtime `__EFMigrationsHistory` assertions.
  - Added `EfCore10UpgradeGate_FreshAndExistingEf8Databases_MigrateAndRunCrudSoftDeleteCleanly` testing both fresh DBs and existing EF Core `8.0.0` DBs with CRUD + soft-delete global query filters.
  - Zero schema changes, zero new packages, zero regressions. (**314/314 tests**)

---

## 6. Upcoming Roadmap (Sprint 27B → v1.0.0 & v1.1)

### Next Gate: **Sprint 27B (`feature/appdata-and-portable-mode`)**
- Move default writable runtime data root to `%LocalAppData%\CustomerIssuesManager\` (SQLite DB, `Attachments/`, `Backups/`, `Logs/`, `settings.json`) so the app runs safely from read-only install directories (e.g., `Program Files`).
- Support **Portable Mode** via a `portable.mode` marker file next to the executable (keeps data root in `AppContext.BaseDirectory`).
- Keep read-only bundled assets (e.g., QuestPDF Arabic TTF fonts) loading from `AppContext.BaseDirectory`.
- Implement **safe, non-destructive first-run legacy migration** (Standard Mode only): WAL-safe atomic copy from `AppContext.BaseDirectory` → `%LocalAppData%\CustomerIssuesManager\`, mandatory `PRAGMA integrity_check` verification, non-destructive copy of `settings.json` / `Attachments/` / `Backups/`, never auto-delete original legacy files, strict idempotency.
- Display active Storage Mode, active paths, and `فتح مجلد البيانات` button in `SettingsWindow` and `DiagnosticWindow`.
- Zero schema changes, zero new NuGet packages.

### Following Gate: **Sprint 27C (Packaging & `v1.0.0` Release)**
- Release publish configuration/scripts, Inno Setup installer (`.iss`), portable ZIP bundle, final release checklist, and `v1.0.0` tag.

### Post-Release: **Sprint 28+ (`v1.1` Track)**
- Planned enhancements tracked in `MASTER_IMPROVEMENT_PLAN.md`.