# PROJECT_STATE.md — Single Source of Truth (`cust_c`)

**Last Updated:** 2026-12-31  
**Baseline Release:** `v1.0.0` (Tag `d46dfdd`, Live on GitHub — Immutable Historical Baseline)  
**Active Phase:** **Stage 0 — Post-`v1.0.0` Governance, Documentation, License & Repo Hygiene**  
**Active Branch:** `chore/post-v1-governance`  
**Stack:** `.NET 10 (LTS)` (`net10.0-windows`) / WPF / `EF Core 10` (`10.0.16`) / `SQLite`  
**License:** Transitioning to **Apache License, Version 2.0** (`LICENSE` + `NOTICE`) post-`v1.0.0` *(historical tag `v1.0.0` remains unchanged)*

---

## 1. Verified `v1.0.0` Baseline Metrics

- **Build Verification:** `dotnet build CustomerIssuesManager.sln -c Release` → **0 errors, 0 warnings**
- **Automated Test Suite:** `dotnet test CustomerIssuesManager.sln -c Release` → **328/328 passing** (isolated from `%LocalAppData%\CustomerIssuesManager\` via `TestPathIsolationInitializer`)
- **Database Schema:** **16** EF Core migrations (zero pending model changes under EF Core 10.0.16)
- **Published `v1.0.0` Release Artifacts (GitHub Release `v1.0.0`):**
  - `CustomerIssuesManager-v1.0.0-win-x64-Setup.exe` (Inno Setup 6, Arabic + English, fixed `AppId={{A7F3C91E-4B28-4D6A-9E12-8C5F1B3D7A04}}`)
  - `CustomerIssuesManager-v1.0.0-win-x64-portable.zip` (self-contained `win-x64` folder + root `portable.mode`)
  - `SHA256SUMS.txt`
- **Post-`v1.0.0` Review Reference Baseline:**
  - Comprehensive code & operational audit: **60 findings** (**2 P0**, **20 P1**, **25 P2**, **13 P3**)
  - Visual & UX inspection: **122 screenshots** audit + `cust_c-ui-review.md`
  - Unified execution roadmap & `T1–T31` acceptance matrix documented in [`MASTER_IMPROVEMENT_PLAN.md`](MASTER_IMPROVEMENT_PLAN.md)

---

## 2. Active Phase & Immediate Next Gate

- **Current Stage:** **Stage 0** (`chore/post-v1-governance`) — Documentation, governance rules (`AGENTS.md`), ADRs (`docs/decisions/`), `Apache-2.0` + `NOTICE` transition, `README.md` rewrite, CI audit, and repo hygiene (`appsettings.json` and obsolete root UX draft removal). Zero C#/XAML behavior changes.
- **Next Stages:**
  - **Stage 1 (`v1.0.1`):** Sprint 28A (`fix/backup-safety-and-lockout`) + Sprint 28B (`fix/ui-terminology-and-usability`) + `T1–T31` & In-Place Upgrade release gate.
  - **Stage 2 (`docs/user-guide-v1.0.1`):** Arabic User Guide (`.md`, `.docx`, `.pdf`, 10–12 pages) + updated `README.md` screenshots.
  - **Stage 3 (`v1.1`):** Zero-behavior-change architectural refactoring (`Sprint 29A` + `Sprint 29B`).
  - **Stage 4 (`v1.2`):** Editable Word/Excel outputs (`Sprint 30A`), daily UX & maintenance tools (`Sprint 30B`), and benchmark-first performance optimization (`Sprint 30C`).
  - **Stage 5 (`v1.3+`):** Timeline/SLA (`Sprint 31`), Bulk Actions & controlled Excel Import (`Sprint 32`), Monthly Management Reports & optional gas-utility extensions (`Sprint 33+`).

---

## 3. Pending Manual Windows Checks (Required Before `v1.0.1`)

The following live Windows runtime checks cannot be automated in headless xUnit tests and **must be executed manually on Windows before releasing `v1.0.1`**:

1. **(a) Non-Admin Employee Full Lifecycle:**
   - Run the installed app under a standard (non-Administrator) Windows user account from a read-only install directory (`C:\Program Files\CustomerIssuesManager\`).
   - Verify end-to-end employee flow: login, create/edit complaint, search/filter, attach/open/delete files, add/edit correspondences, export Excel/PDF, and backup creation using `%LocalAppData%\CustomerIssuesManager\`.
2. **(b) Attachment Delete & Recycle-Bin Confirmation Dialogs:**
   - Verify modal behavior, proper `Owner` window attachment (cannot get buried behind main/detail windows), clean dismissal (`Esc`, `X`, Cancel button), and zero double-execution on rapid Enter or double-click.
3. **(c) Corrupted/Read-Only DB Startup & Windowless Release Launch:**
   - Test startup against an intentionally corrupted SQLite file and against a read-only DB/folder to confirm graceful Arabic error handling without unhandled crashes.
   - Launch the Release `CustomerIssuesManager.exe` directly from Explorer and verify it starts cleanly with **no background Console window**.

---

## 4. Workspace, Stack & Approved Packages

- **Solution:** `C:\Projects\cust_c\CustomerIssuesManager.sln`
- **Projects (all `net10.0-windows`):**
  - `CustomerIssuesManager` (WPF UI, `ApplicationIcon`: `Assets\app.ico`, PerMonitorV2 `app.manifest`)
  - `CustomerIssuesManager.Core` (Domain models, EF Core 10, SQLite, services, migrations)
  - `CustomerIssuesManager.Core.Tests` (xUnit test suite)
- **Read-Only Legacy Reference:** `C:\Projects\cust_test5\` (strictly read-only)
- **Approved Installed Packages:**
  - `Microsoft.EntityFrameworkCore.Sqlite` / `.Design` (`10.0.16`, MIT)
  - `Microsoft.Extensions.DependencyInjection` / `.Abstractions` (`10.0.16`, MIT)
  - `ClosedXML` (`0.105.1`, MIT) — Excel `.xlsx` export
  - `CsvHelper` (`30.0.1`, Apache-2.0 / MS-PL) — CSV parsing in tests / CSV utilities
  - `QuestPDF` (`2026.9.2`, Community License) — RTL Arabic PDF archiving with bundled Cairo TTF fonts (`Assets\Fonts\Cairo-Regular.ttf`, `Cairo-Bold.ttf`, `OFL.txt`)
  - `Microsoft.NET.Test.Sdk` (`17.11.1`), `xunit` (`2.9.2`), `xunit.runner.visualstudio` (`2.8.2`) *(test project only)*
- **Pre-Approved Planned Package (Stage 4 / Sprint 30A):**
  - `DocumentFormat.OpenXml` (MIT, Apache-2.0 compatible) — editable RTL Arabic `.docx` outputs & templates
- **CI Workflow:** `.github/workflows/dotnet-desktop.yml` (`windows-latest`, `dotnet-version: 10.0.x`; audit & Required Check plan documented in [`docs/decisions/ci-policy.md`](docs/decisions/ci-policy.md))

---

## 5. Runtime Storage & Packaging Contract

- **Standard Mode (Default):** `%LocalAppData%\CustomerIssuesManager\` (`CustomerIssues.db`, `Attachments\`, `Backups\`, `Logs\`, `settings.json`). Safe under read-only `Program Files`.
- **Portable Mode:** Triggered by `portable.mode` beside `CustomerIssuesManager.exe` → Data Root = `AppContext.BaseDirectory`.
- **Legacy First-Run Migration (`LegacyDataMigrationService`):** Non-destructive, WAL-safe, read-only-source-safe copy from `AppContext.BaseDirectory` → `%LocalAppData%\CustomerIssuesManager\` verified by `PRAGMA integrity_check == "ok"`.
- **Packaging Pipeline:** `packaging/build-release.ps1` (`win-x64` Self-Contained Folder, `PublishSingleFile=false`, sanity checks) + `packaging/installer.iss` (fixed `AppId`, preserves `%LocalAppData%` on upgrade/uninstall).

---

## 6. Governance & Architecture Decision Records

- Rules & Conventions: [`AGENTS.md`](AGENTS.md)
- Unified Post-`v1.0.0` Roadmap & `T1–T31` Matrix: [`MASTER_IMPROVEMENT_PLAN.md`](MASTER_IMPROVEMENT_PLAN.md)
- Product ADRs (`ADR-01` – `ADR-07`): [`docs/decisions/product-decisions.md`](docs/decisions/product-decisions.md)
- Backup & Retention Policy Spec: [`docs/decisions/backup-policy.md`](docs/decisions/backup-policy.md)
- CI Audit & Branch Protection Policy: [`docs/decisions/ci-policy.md`](docs/decisions/ci-policy.md)
