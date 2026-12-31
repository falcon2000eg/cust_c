# AGENTS.md — Project Rules for `cust_c`

> **Scope of this file:** Permanent engineering, governance, UX rules, and verified release baseline reference (`v1.0.1` + Phase 2). Live sprint progress, active branch status, and volatile tracking belong exclusively in `PROJECT_STATE.md`.

## 1. Architecture, Baseline & Workspace
- **Stack & License:** `.NET 10` LTS (`net10.0-windows`) WPF desktop application in C#, `EF Core 10`, `SQLite`; licensed under **Apache-2.0** + bundled **`NOTICE`** (post-`v1.0.0`).
- **Verified Baseline (`v1.0.1` + Phase 2):** Published release **`v1.0.1`** (after immutable historical baseline `v1.0.0`, tag `d46dfdd`), **361/361 passing Release tests**, **17 EF Core 10 migrations** (never edit existing migrations).
- **Projects:**
  - `CustomerIssuesManager` — WPF UI (XAML, code-behind, ViewModels, dialogs).
  - `CustomerIssuesManager.Core` — Domain models, EF Core `DbContext`, services, formatters, migrations.
  - `CustomerIssuesManager.Core.Tests` — xUnit automated test suite (isolated from `%LocalAppData%`).
- **`v1.0.1` Architecture Facts:**
  - 2-role RBAC (`Admin` / `Employee` only).
  - Data storage modes: `%LocalAppData%` (Standard Mode) + `portable.mode` (Portable Mode) via `DatabasePathResolver`.
  - 4-tab `SettingsWindow` with isolated per-tab reset.
  - Shared UI/validation primitives: `ArabicConfirmDialog`, localized `DatePicker` (`yyyy/MM/dd` / «اختر تاريخاً»), `ValidationHelper`, and `SubscriberNumber` 14-digit format (`SubscriberNumberFormatter`; never invent meanings for the 7 groups).
- **Legacy Reference:** `../cust_test5/` is **STRICTLY READ-ONLY**. Never edit, format, or commit inside it.
- **Core UI Isolation:** `CustomerIssuesManager.Core` must **NEVER** call `MessageBox.Show` or reference WPF UI types (`System.Windows.*`). Core services must return structured result objects and leave all UI presentation to `CustomerIssuesManager`.
- **Permanently Excluded Features:** **No Database Encryption** and **No Dark Mode** — must never be proposed or added.

## 2. Planning & Scope Discipline
- **Plan First:** For any code-changing task, present a concise Implementation Plan (files to change, schema impact, risks, verification steps) and **STOP**. Wait for explicit user approval (`Approved`) before editing any file.
- **Scope Discipline:** Modify only files strictly required for the current task (plus `App.xaml.cs` for DI, `.csproj`, and EF Core auto-generated migration/snapshot files when needed). Never perform unrelated refactoring or formatting sweeps.
- **Separation of Concerns:** Never mix large structural refactoring with behavior or feature changes in the same branch or PR.

## 3. Git, Encoding & Repository Hygiene
- **Immutable Baseline:** Tag `v1.0.0` (`d46dfdd`) is an immutable historical baseline. **NEVER** move, edit, delete, or force-push any Git tag.
- **Branch Discipline:** One branch = one clear goal, branched from up-to-date `main`. Pull Request required; never commit directly to `main`.
- **Forbidden Runtime/Artifact Commits:** Never stage or commit `*.db`, `*.db-wal`, `*.db-shm`, `Backups/`, `Attachments/`, `settings.json`, `Logs/`, `portable.mode`, `artifacts/`, or stray log/debug files.
- **CI Workflows:** Do **NOT** modify or delete `.github/workflows/*` without an approved ADR documenting the change.
- **Installer Encoding Guardrail (`packaging/*.iss`):** Inno Setup 6 scripts (`packaging/*.iss`) MUST retain **UTF-8 with BOM (`EF BB BF`)** and **`CRLF`** line endings for Arabic installer text (enforced via `.gitattributes` and `.editorconfig`).

## 4. Database, Migrations & Domain Integrity
- **Immutable Migrations:** Never edit any of the existing 17 EF Core 10 migrations or rewrite historical snapshot metadata.
- **Forward-Only Safe Schema Changes:** Every schema change must be a new EF Core migration (`dotnet ef migrations add <Name> --project CustomerIssuesManager.Core`). New columns on existing tables must be nullable or define a safe default.
- **Production & Pre-Migration Safety:** Never run `dotnet ef database update` against a real user database. Preserve automatic pre-migration safety backups (`SqliteConnection.BackupDatabase`) and always verify new migrations against an isolated copy of a `v1.0.0` database with pre/post row-count assertions.
- **Transaction Safety:** Never swallow exceptions inside `Rollback` blocks — log and/or propagate rollback failures cleanly.
- **Subscriber Number (`رقم المشترك`):** Canonical format via `SubscriberNumberFormatter` is 7 two-digit groups joined by slashes (`01/09/15/15/01/01/00`, 14 digits total) stored in a single column. Never invent labels or business meanings for the 7 groups. Preserve legacy non-conforming rows verbatim without breaking saveability. Duplicate subscriber numbers must trigger a clear non-blocking Arabic warning (allowing confirmation to save) — never hard-block duplicates.
- **Numbering & Audit Integrity:** Preserve yearly correspondence numbering (`SequenceCounters` / `YearlySequenceNumber`) and `AuditLogs` integrity (`AuditLogs.CaseId` nullable with `DeleteBehavior.SetNull`).

## 5. Backup, Restore & Data Safety Rules
- **Atomic Backup Pipeline:** Every backup must follow:
  1. Write to a temporary `.tmp` file.
  2. Flush and close all file streams and SQLite connections.
  3. Verify integrity (`PRAGMA integrity_check` for SQLite DB; Manifest & SHA-256 verification for full ZIP archives).
  4. Atomically move/replace into the final destination path.
- **Failure Isolation:** On any backup error or cancellation, delete the `.tmp` artifact immediately and **NEVER** hide, corrupt, or overwrite the last valid backup.
- **Restore Safety:** Always call `SqliteConnection.ClearAllPools()` before replacing the active database file and preserve `Archived_Restore_*` safety archives of pre-restore data.

## 6. Locked Arabic UI Terminology & UX Standards
- **Record Terminology:** Always use formal Arabic **«شكوى / شكاوى / الشكوى / الشكاوى / موضوع الشكوى / رقم الشكوى»** across all UI labels, dialogs, headers, exports, reports, and documentation (**zero «قضية»**). Never interchange «قضية», «مشكلة», or «حالة» to refer to the complaint record.
- **Workflow Status Terminology:** Reserve **«حالة»** strictly for workflow/system status (e.g., جديدة، قيد المعالجة، مغلقة).
- **Field Distinction:** Always distinguish **«عنوان السكن»** (residential address) from **«موضوع الشكوى»** (complaint subject).
- **Clean Formal Arabic:** Use clear, formal Arabic everywhere in user-facing UI. Never leave untranslated English strings (e.g., `Select a date`) or technical jargon/acronyms (e.g., `WCAG AA`) in user-facing window titles, labels, or messages.
- **Date Display Format:** Display dates as `yyyy/MM/dd` via UI formatters/converters and localized `DatePicker` («اختر تاريخاً») without changing underlying database storage, sorting, or parsing.
- **Semantic Colors:** Reserve red strictly for destructive actions (such as permanent delete). Never style Exit, Close, or Cancel buttons in red.

## 7. Reports, Exports & Official User Guide
- **Reports & Exports Priority (`v1.1+`):** Prioritize editable **Word (`.docx`)** (`DocumentFormat.OpenXml`, MIT, with full Arabic RTL XML support: `BiDi`, `RightToLeftText`, `BiDiVisual`) and **Excel (`.xlsx`)** (`ClosedXML`, MIT).
- **Archiving & Print Outputs:** Retain **PDF** (`QuestPDF`, Community License — `QuestPDF.Settings.License = LicenseType.Community;`, using bundled OFL Arabic TTF fonts) and native WPF `FlowDocument` RTL printing without expanding PDF-only features.
- **Formula-Injection Protection:** Always preserve CSV and Excel formula-injection sanitization for values starting with `=`, `+`, `-`, or `@`.
- **Official User Guide Pipeline (Phase 2):** Maintain the canonical Arabic user guide in `docs/user-guide.md` and generate text-only (zero screenshots) `docs/CustomerIssuesManager-UserGuide-v1.0.1.docx` and `docs/CustomerIssuesManager-UserGuide-v1.0.1.pdf` via `scripts/build-user-guide.ps1` + `scripts/postprocess_docx_rtl.py`.

## 8. Licensing & Dependencies
- **License:** Project is licensed under **Apache License, Version 2.0** (`LICENSE` + bundled `NOTICE`) for all post-`v1.0.0` development (`v1.0.0` remains historically unchanged).
- **NuGet Package Gate:** Never add a NuGet package unless explicitly approved by the user with documented **package name**, **license**, **Apache-2.0 compatibility**, and **technical justification**.

## 9. Quality Gate & Honest Verification
- **Verify Before Changing:** Always inspect existing code and conventions before editing.
- **Required Build & Test Gate:** Every change must pass `dotnet build -c Release` (0 warnings, 0 errors) and `dotnet test -c Release` (100% pass), followed by a full `git diff` review.
- **Honest Verification:** Never claim to have clicked WPF UI buttons, verified Windows DPI/screen rendering, or tested physical printers unless actually executed on a live Windows session. Always list pending manual Windows UI checks explicitly for the human operator.
