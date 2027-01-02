# AGENTS.md — Project Rules for `cust_c`

> **Scope of this file:** Permanent engineering, governance, UX rules, and verified baseline reference (**Published `v2.0.0` Baseline**). Live sprint progress, active branch status, and post-`v2.0.0` backlog tracking belong in `PROJECT_STATE.md` and `docs/ROADMAP_V3.md`.

## 1. Post-`v2.0.0` Governance Rule (`docs/ROADMAP_V3.md`)
1. **Archived Pre-`v2.0.0` Stabilization Records:** `docs/PRE_V2_STABILIZATION_PLAN.md`, `REVIEW_PROGRESS.md`, and `docs/PRE_V2_FINAL_REPORT.md` are **completed and archived** historical records closed with the official `v2.0.0` release. They are no longer active pre-change gates.
2. **Consult Roadmap Before Planning:** Before planning any new sprint, feature, or refactor after `v2.0.0`, the agent MUST read `docs/ROADMAP_V3.md` alongside `PROJECT_STATE.md` to classify the item strictly into:
   - **`v2.x`** — safe, non-breaking enhancements (`0` Migrations).
   - **`v3.0`** — schema or compatibility changes requiring new forward-only EF Core migrations (`Migrations #24+`, led by `AUD-005`).
   - **`Locked Out-of-Scope`** — permanently deferred/excluded items (must not be proposed or scheduled without an approved superseding ADR).
3. **Post-Sprint State & Roadmap Updates:** At the end of every sprint or wave, update `PROJECT_STATE.md` (and `docs/ROADMAP_V3.md` whenever roadmap items are closed, promoted, or refined) before closing the branch.

## 2. Architecture, Baseline & Workspace
- **Stack & License:** `.NET 10` LTS (`net10.0-windows`) WPF desktop application in C#, `EF Core 10` (`10.0.16`), `SQLite`; licensed under **Apache-2.0** (`LICENSE`) + bundled **`NOTICE`** (post-`v1.0.0`).
- **Immutable Historical & Release Milestones:**
  - **`v1.0.0`** (tag `d46dfdd`): `328` tests, `16` migrations — immutable historical baseline.
  - **`v1.0.1`**: `361` tests, `17` migrations — immutable release milestone.
  - **`v1.3.0`**: `433` tests, `19` migrations — immutable release milestone.
  - **`v2.0.0`** (tag `v2.0.0`, merged on `main` at `1250f7d`): **`569 / 569`** tests, **`23`** migrations — **latest published GitHub release**.
- **Verified Published `v2.0.0` Baseline:**
  - **Build & Test Baseline:** `dotnet build CustomerIssuesManager.sln -c Release --no-incremental` (**0 warnings, 0 errors**) and **`569 / 569` passing xUnit Release tests** twice consecutively (`%LocalAppData%\CustomerIssuesManager` untouched), with **`38/38` WPF windows/dialogs + `11/11` panels STA-covered**, **`24/24` DI-verified**, and **`0` NuGet vulnerabilities**.
  - **Migrations Baseline:** **23 immutable EF Core 10 migrations** (`#1`–`#23`, `0` `PendingModelChangesWarning`; `#20`–`#22` added in Sprints 35–37 and `#23 AddCorrespondenceAttachmentLink` added in Wave `G1`, keeping `Attachments` without `IsDeleted` and `DeleteBehavior.SetNull`). Never edit any of the 23 existing migrations.
  - **`v2.0.0` Delivered Scope & UI/Output Parity:**
    - **Sprints 34–39:** `v2.0` design audit (`docs/v2-design-audit.md`), Migrations `#20`–`#22` (`AddV2LookupsAndCaseSubscriberMeterFields`, `AddCaseMeterFaultsAndReadingErrors`, `AddCaseTamperingAndSubscriberTransfers` — admin lookup lists, subscriber types/activities, meter data, fault/reading-error details, tampering, and subscriber-number transfers), Flexible Excel Report Builder (`FlexibleExcelReportService`, `FlexibleReportFieldCatalog`, ClosedXML + `StreamingExcelExporter` SAX streaming, `FlexibleReportBuilderWindow`), backup/restore & upgrade safety hardening (`R1`–`R5`), and the 19-page Arabic User Guide (`v2.0.0`).
    - **Stabilization, Waves `G1`–`G3` & `Sprint 40`:** `25` columns (`A..Y`) across Excel/KPI/SAX/CSV exports, `28` Word template placeholders, `15` columns in `سجل المراسلات.xlsx` within `Dossier ZIP`, correspondence scan attachment linking (Migration `#23`), attachment description editing (max `500` characters), dedicated `الطباعة والتقارير ▾` dropdown menus, and «العودة للوحة التحكم» with neutral «خروج» under `المزيد ▾`.
- **Projects:**
  - `CustomerIssuesManager` — WPF UI (XAML, code-behind, ViewModels, dialogs).
  - `CustomerIssuesManager.Core` — Domain models, EF Core `DbContext`, services, formatters, migrations.
  - `CustomerIssuesManager.Core.Tests` — xUnit automated test suite (isolated from `%LocalAppData%`).
- **Locked Architecture & DI Guardrails:**
  - **Core UI Isolation:** `CustomerIssuesManager.Core` is **100% compiler-enforced WPF-free** — it must **NEVER** call `MessageBox.Show` or reference WPF UI types (`System.Windows.*`). Core services must return structured result objects and leave all UI presentation to `CustomerIssuesManager`.
  - **RBAC, Storage & Settings:** 2-role RBAC (`Admin` / `Employee` only); `%LocalAppData%` (Standard Mode) + `portable.mode` (Portable Mode) via `DatabasePathResolver`; 4-tab `SettingsWindow` with isolated per-tab reset.
  - **DI & WPF Window Safety:** Every DI-registered service, ViewModel, and window/dialog must have a single unambiguous `public` constructor; preserve real `App.ConfigureServices` DI validation (`ValidateScopes = true, ValidateOnBuild = true`) and STA instantiation / `InitializeComponent()` safety tests on WPF windows and dialogs.
  - **Shared Primitives:** `ArabicConfirmDialog`, localized `DatePicker` (`yyyy/MM/dd` / «اختر تاريخاً»), `ValidationHelper`, and `SubscriberNumber` 14-digit format (`SubscriberNumberFormatter`; never invent meanings for the 7 groups).
  - **Legacy Reference:** `../cust_test5/` is **STRICTLY READ-ONLY**. Never edit, format, or commit inside it.
  - **Permanently Excluded Features (`ADR-02`, `ADR-03`):** **No Database Encryption (`SQLCipher`)** and **No Dark Mode** — must never be proposed or added (see `docs/decisions/product-decisions.md`).
  - **Measured Performance Only (`ADR-07`):** No speculative performance rewrites without Cold/Warm before-and-after measurements on `test-baseline-20k` (reference: `docs/performance-benchmark-30c.md`).

## 3. Planning & Scope Discipline
- **Plan First:** For any code-changing task, present a concise Implementation Plan (files to change, schema impact, risks, verification steps) and **STOP**. Wait for explicit user approval (`Approved`) before editing any file.
- **Scope Discipline:** Modify only files strictly required for the current task (plus `App.xaml.cs` for DI, `.csproj`, and EF Core auto-generated migration/snapshot files when needed). Never perform unrelated refactoring or formatting sweeps.
- **Separation of Concerns:** Never mix large structural refactoring with behavior or feature changes in the same branch or PR.

## 4. Git, Encoding & Repository Hygiene
- **Immutable Baseline:** Tag `v1.0.0` (`d46dfdd`) is an immutable historical baseline. **NEVER** move, edit, delete, or force-push any Git tag.
- **Branch Discipline:** One branch = one clear goal, branched from up-to-date `main`. Pull Request required; never commit directly to `main`.
- **Forbidden Runtime/Artifact Commits:** Never stage or commit `*.db`, `*.db-wal`, `*.db-shm`, `Backups/`, `Attachments/`, `settings.json`, `Logs/`, `portable.mode`, `artifacts/`, `scratch/`, or stray log/debug files.
- **CI Workflows:** Do **NOT** modify or delete `.github/workflows/*` without an approved ADR documenting the change (see `docs/decisions/ci-policy.md`).
- **Installer Encoding & Safety Guardrail (`packaging/installer.iss` / `packaging/*.iss`):** Inno Setup 6 scripts (`packaging/*.iss`) MUST retain **UTF-8 with BOM (`EF BB BF`)** and **`CRLF`** line endings for Arabic installer text (enforced via `.gitattributes` and `.editorconfig`), preserve the permanent `AppId={{A7F3C91E-4B28-4D6A-9E12-8C5F1B3D7A04}}`, and contain **zero** `[UninstallDelete]` rules or `{localappdata}` targeting.

## 5. Database, Migrations & Domain Integrity
- **Immutable Migrations:** Never edit any of the **23 existing EF Core 10 migrations** (`#1`–`#23`, including `#23 AddCorrespondenceAttachmentLink` where `Attachments` remains without `IsDeleted` and uses `DeleteBehavior.SetNull`) or rewrite historical snapshot metadata.
- **Forward-Only Safe Schema Changes:** Every schema change must be a new EF Core migration (`dotnet ef migrations add <Name> --project CustomerIssuesManager.Core`) with `0` `PendingModelChangesWarning`. New columns on existing tables must be nullable or define a safe default.
- **Production & Pre-Migration Safety:** Never run `dotnet ef database update` against a real user database. Preserve automatic pre-migration safety backups (`SqliteConnection.BackupDatabase`) and always verify new migrations against an isolated copy of a `v1.0.0` database with pre/post row-count assertions.
- **Transaction Safety:** Never swallow exceptions inside `Rollback` blocks — log and/or propagate rollback failures cleanly.
- **Subscriber Number (`رقم المشترك`):** Canonical format via `SubscriberNumberFormatter` is 7 two-digit groups joined by slashes (`01/09/15/15/01/01/00`, 14 digits total) stored in a single column. Never invent labels or business meanings for the 7 groups. Preserve legacy non-conforming rows verbatim without breaking saveability. Duplicate subscriber numbers must trigger a clear non-blocking Arabic warning (allowing confirmation to save) — never hard-block duplicates.
- **Numbering & Audit Integrity:** Preserve yearly correspondence numbering (`SequenceCounters` / `YearlySequenceNumber`) and `AuditLogs` integrity (`AuditLogs.CaseId` nullable with `DeleteBehavior.SetNull`).

## 6. Backup, Restore & Data Safety Rules (`docs/decisions/backup-policy.md`)
- **Atomic Backup Pipeline:** Every backup must follow:
  1. Write to a temporary `.tmp` file.
  2. Flush and close all file streams and SQLite connections.
  3. Verify integrity (`PRAGMA integrity_check` for SQLite DB; Manifest & SHA-256 verification for full ZIP archives).
  4. Atomically move/replace into the final destination path.
- **Failure Isolation:** On any backup error or cancellation, delete the `.tmp` artifact immediately and **NEVER** hide, corrupt, or overwrite the last valid backup.
- **Restore & Upgrade Safety (`R1`–`R5`):** Always call `SqliteConnection.ClearAllPools()` before replacing the active database file, preserve `Archived_Restore_*` safety archives of pre-restore data, and uphold Sprint 39 restore/upgrade guards (schema-version blocking, upgrade warnings, dirty-edit/active-operation guards, window quiesce/reload, WAL checkpointing, and atomic rollback).

## 7. Locked Arabic UI Terminology & UX Standards (`ADR-01`)
- **Record Terminology:** Always use formal Arabic **«شكوى / شكاوى / الشكوى / الشكاوى / موضوع الشكوى / رقم الشكوى»** across all UI labels, dialogs, headers, exports, reports, and documentation (**zero «قضية»**). Never interchange «قضية», «مشكلة», or «حالة» to refer to the complaint record.
- **Workflow Status Terminology:** Reserve **«حالة»** strictly for workflow/system status (e.g., جديدة، قيد المعالجة، مغلقة).
- **Field Distinction:** Always distinguish **«عنوان السكن»** (residential address) from **«موضوع الشكوى»** (complaint subject).
- **Clean Formal Arabic:** Use clear, formal Arabic everywhere in user-facing UI. Never leave untranslated English strings (e.g., `Select a date`) or technical jargon/acronyms (e.g., `WCAG AA`) in user-facing window titles, labels, or messages.
- **Date Display Format:** Display dates as `yyyy/MM/dd` via UI formatters/converters and localized `DatePicker` («اختر تاريخاً») without changing underlying database storage, sorting, or parsing.
- **Typography, `AppTheme.xaml` & Semantic Colors:** Follow `AppTheme.xaml` typography tokens and vector icons strictly (**zero emoji** in UI chrome, **zero hardcoded numeric `FontSize`** values). Reserve red strictly for destructive actions (such as permanent delete). Never style Exit, Close, or Cancel buttons in red.

## 8. Reports, Exports & Official User Guide (`ADR-05`)
- **Reports & Exports Priority (`ADR-05`):** Prioritize editable **Word (`.docx`)** (`DocumentFormat.OpenXml`, MIT, with full Arabic RTL XML support: `BiDi`, `RightToLeftText`, `BiDiVisual`, validated with **`OpenXmlValidator == 0`** schema errors) and **Excel (`.xlsx`)** (`ClosedXML`, MIT, plus `StreamingExcelExporter` SAX streaming for large exports).
- **Archiving & Print Outputs:** Retain **PDF** (`QuestPDF`, Community License — `QuestPDF.Settings.License = LicenseType.Community;`, using bundled OFL Arabic TTF fonts) and native WPF `FlowDocument` RTL printing without expanding PDF-only features.
- **Formula-Injection Protection (OWASP 6-Trigger):** Always preserve CSV and Excel formula-injection sanitization across all exported sheets/cells for values starting with any of the 6 OWASP triggers (`=`, `+`, `-`, `@`, `\t`, `\r` — checking raw leading `\t`/`\r` before trimming).
- **Official User Guide & Release Packaging Order:** Maintain the canonical Arabic user guide in `docs/user-guide.md` and regenerate the text-only (zero screenshots) 19-page `docs/CustomerIssuesManager-UserGuide-v<Version>.docx` and `.pdf` directly under `docs/` via `scripts/build-user-guide.ps1` + `scripts/postprocess_docx_rtl.py` **before** running `packaging/build-release.ps1`. Always generate `artifacts/release-notes-v<Version>.md` **after** `packaging/build-release.ps1` completes (since step `2/6` cleans `artifacts/`).

## 9. Licensing & Dependencies (`ADR-04`)
- **License:** Project is licensed under **Apache License, Version 2.0** (`LICENSE` + bundled `NOTICE`) for all post-`v1.0.0` development (`v1.0.0` remains historically unchanged).
- **NuGet Package Gate:** Never add a NuGet package unless explicitly approved by the user with documented **package name**, **license**, **Apache-2.0 compatibility**, and **technical justification**.

## 10. Quality Gate & Honest Verification
- **Verify Before Changing:** Always inspect existing code and conventions before editing.
- **Required Build & Test Gate:** Every code change must pass `dotnet build CustomerIssuesManager.sln -c Release --no-incremental` (`0` warnings, `0` errors) and `dotnet test CustomerIssuesManager.sln -c Release --no-build` (100% pass; current published `v2.0.0` baseline `569/569`, verified twice consecutively with `%LocalAppData%\CustomerIssuesManager` untouched), followed by a full `git diff` review.
- **Honest Verification:** Never claim to have clicked WPF UI buttons, verified Windows DPI/screen rendering, or tested physical printers unless actually executed on a live Windows session. Always list pending manual Windows UI checks explicitly for the human operator.
