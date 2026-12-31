# AGENTS.md — Project Rules for `cust_c`

> **Scope of this file:** Permanent engineering, governance, and UX rules ONLY. Never store volatile metrics (test counts, migration counts, release dates, or active sprint status) here — live state belongs exclusively in `PROJECT_STATE.md`.

## 1. Architecture & Workspace
- **Stack:** `.NET 10` (`net10.0-windows`) WPF desktop application in C#, `EF Core 10`, `SQLite`.
- **Projects:**
  - `CustomerIssuesManager` — WPF UI (XAML, code-behind, ViewModels, dialogs).
  - `CustomerIssuesManager.Core` — Domain models, EF Core `DbContext`, services, formatters, migrations.
  - `CustomerIssuesManager.Core.Tests` — xUnit automated test suite (isolated from `%LocalAppData%`).
- **Legacy Reference:** `../cust_test5/` is **STRICTLY READ-ONLY**. Never edit, format, or commit inside it.
- **Core UI Isolation:** `CustomerIssuesManager.Core` must **NEVER** call `MessageBox.Show` or reference WPF UI types (`System.Windows.*`). Core services must return structured result objects and leave all UI presentation to `CustomerIssuesManager`.

## 2. Planning & Scope Discipline
- **Plan First:** For any code-changing task, present a concise Implementation Plan (files to change, schema impact, risks, verification steps) and **STOP**. Wait for explicit user approval (`Approved`) before editing any file.
- **Scope Discipline:** Modify only files strictly required for the current task (plus `App.xaml.cs` for DI, `.csproj`, and EF Core auto-generated migration/snapshot files when needed). Never perform unrelated refactoring or formatting sweeps.
- **Separation of Concerns:** Never mix large structural refactoring with behavior or feature changes in the same branch or PR.

## 3. Git & Repository Hygiene
- **Immutable Baseline:** Tag `v1.0.0` (`d46dfdd`) is an immutable historical baseline. **NEVER** move, edit, delete, or force-push any Git tag.
- **Branch Discipline:** One branch = one clear goal, branched from up-to-date `main`. Pull Request required; never commit directly to `main`.
- **Forbidden Runtime/Artifact Commits:** Never stage or commit `*.db`, `*.db-wal`, `*.db-shm`, `Backups/`, `Attachments/`, `settings.json`, `Logs/`, `portable.mode`, `artifacts/`, or stray log/debug files.
- **CI Workflows:** Do **NOT** modify or delete `.github/workflows/*` without an approved ADR documenting the change.

## 4. Database, Migrations & Domain Integrity
- **Immutable Migrations:** Never edit any existing EF Core migration or rewrite historical snapshot metadata.
- **Forward-Only Safe Schema Changes:** Every schema change must be a new EF Core migration (`dotnet ef migrations add <Name> --project CustomerIssuesManager.Core`). New columns on existing tables must be nullable or define a safe default.
- **Production Safety:** Never run `dotnet ef database update` against a real user database. Always verify new migrations against an isolated copy of a `v1.0.0` database with pre/post row-count assertions.
- **Transaction Safety:** Never swallow exceptions inside `Rollback` blocks — log and/or propagate rollback failures cleanly.
- **Subscriber Number (`رقم المشترك`):** Canonical format via `SubscriberNumberFormatter` is 7 two-digit groups joined by slashes (`01/09/15/15/01/01/00`, 14 digits total) stored in a single column. Never invent labels or business meanings for the 7 groups. Preserve legacy non-conforming rows verbatim without breaking saveability. Duplicate subscriber numbers must trigger a clear non-blocking Arabic warning (allowing confirmation to save) — never hard-block duplicates.
- **Numbering & Audit Integrity:** Preserve yearly correspondence numbering (`SequenceCounters` / `YearlySequenceNumber`) and `AuditLogs` integrity (`AuditLogs.CaseId` nullable with `DeleteBehavior.SetNull`).

## 5. Backup & Data Safety Rules
- **Atomic Backup Pipeline:** Every backup must follow:
  1. Write to a temporary `.tmp` file.
  2. Flush and close all file streams and SQLite connections.
  3. Verify integrity (`PRAGMA integrity_check` for SQLite DB; Manifest & SHA-256 verification for full ZIP archives).
  4. Atomically move/replace into the final destination path.
- **Failure Isolation:** On any backup error or cancellation, delete the `.tmp` artifact immediately and **NEVER** hide, corrupt, or overwrite the last valid backup.

## 6. Locked Arabic UI Terminology & UX Standards
- **Record Terminology:** Always use **«شكوى / شكاوى / موضوع الشكوى»** for the complaint record across all UI labels, dialogs, headers, and exports. Never interchange «قضية», «مشكلة», or «حالة» to refer to the complaint record.
- **Workflow Status Terminology:** Reserve **«حالة»** strictly for workflow status (e.g., جديدة، قيد المعالجة، مغلقة).
- **Field Distinction:** Always distinguish **«عنوان السكن»** (residential address) from **«موضوع الشكوى»** (complaint subject).
- **Clean Formal Arabic:** Use clear, formal Arabic everywhere in user-facing UI. Never leave untranslated English strings (e.g., `Select a date`) or technical jargon/acronyms (e.g., `WCAG AA`) in user-facing window titles, labels, or messages.
- **Date Display Format:** Display dates as `yyyy/MM/dd` strictly through UI formatters/converters without changing underlying database storage, sorting, or parsing.
- **Semantic Colors:** Reserve red strictly for destructive actions (such as permanent delete). Never style Exit, Close, or Cancel buttons in red.

## 7. Document Outputs & Export Security
- **Primary Editable Outputs:**
  - **Excel (`.xlsx`)** via `ClosedXML` (MIT).
  - **Word (`.docx`)** via `DocumentFormat.OpenXml` (MIT) with full Arabic RTL XML support (`BiDi`, `RightToLeftText`, `BiDiVisual`).
- **Archiving & Print Outputs:** Retain **PDF** (`QuestPDF`, Community License — `QuestPDF.Settings.License = LicenseType.Community;`, using bundled OFL Arabic TTF fonts) and native WPF `FlowDocument` printing without expanding PDF-only features.
- **Formula-Injection Protection:** Always preserve CSV and Excel formula-injection sanitization for values starting with `=`, `+`, `-`, or `@`.

## 8. Licensing & Dependencies
- **License:** Project is licensed under **Apache License, Version 2.0** (`LICENSE` + `NOTICE`) for all post-`v1.0.0` development (`v1.0.0` remains historically unchanged).
- **NuGet Package Gate:** Never add a NuGet package unless explicitly approved by the user with documented **package name**, **license**, **Apache-2.0 compatibility**, and **technical justification**.

## 9. Quality Gate & Honest Verification
- **Verify Before Changing:** Always inspect existing code and conventions before editing.
- **Required Build & Test Gate:** Every change must pass `dotnet build -c Release` (0 errors) and `dotnet test` (100% pass), followed by a full `git diff` review.
- **Honest Verification:** Never claim to have clicked WPF UI buttons, verified Windows DPI/screen rendering, or tested physical printers unless actually executed on a live Windows session. Always list pending manual Windows UI checks explicitly for the human operator.
