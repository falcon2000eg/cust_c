# AGENTS.md — Project Rules for cust_c

## Architecture & Workspace
- Project: Customer Issues Manager (.NET 8 WPF desktop app in C#, SQLite via EF Core).
- `CustomerIssuesManager/` — WPF UI (XAML + code-behind).
- `CustomerIssuesManager.Core/` — Models, EF Core DbContext, services, migrations.
- `CustomerIssuesManager.Core.Tests/` — xUnit tests for Core logic (created in Phase 0).
- `../cust_test5/` — Legacy Python reference. STRICTLY READ-ONLY. Never edit, format, or commit inside it.

## Non-Negotiable Engineering Rules
1. **Plan First:** For any code-changing task, present a concise Implementation Plan (files to change, schema impact, risks) and STOP. Wait for explicit user approval ("Approved") before editing any file.
2. **Branch Hygiene:** One feature per branch created from up-to-date `main`. Never commit directly to `main`.
3. **Scope Discipline:** Modify only files required for the current task (plus `App.xaml.cs` for DI, `.csproj`, and EF Core auto-generated migration/snapshot files when strictly needed). No unrelated refactoring or formatting sweeps.
4. **Database & Migrations:** Every schema change must be a NEW EF Core migration (`dotnet ef migrations add <Name> --project CustomerIssuesManager.Core`). Never edit an existing migration. New columns on existing tables must be nullable or have a safe default. Never run `dotnet ef database update` against a real user database.
5. **UI Language:** All user-facing strings, labels, and error messages must be clear **Egyptian Arabic**. Do not rewrite existing Arabic strings unless the task requires it.
6. **NuGet Packages:** Never add a NuGet package unless explicitly pre-approved in the prompt or confirmed by the user with package name and license.
7. **Forbidden Files:** Never touch `.github/workflows`. Never stage or commit `*.db`, `*.db-wal`, `*.db-shm`, `Backups/`, `Attachments/`, or `settings.json`.
8. **Core Conventions:**
   - Subscriber number (`رقم المشترك`) canonical format: 7 two-digit groups joined by slashes (`01/09/15/15/01/01/00`, 14 digits total), stored in one column. Never invent labels/meanings for the 7 groups. Old non-conforming rows remain untouched.
   - Preserve yearly correspondence numbering and AuditLogs integrity.
9. **Honest Verification:** Never claim to have clicked WPF UI buttons or tested physical printers. Your verification is strictly `dotnet build -c Release` + `dotnet test` + code inspection. List manual UI checks for the human to run.
## Locked Project Decisions
- Duplicate SubscriberNumber: show a clear Egyptian Arabic warning (mentioning existing matching case count/details) and allow the user to proceed with saving if confirmed. Never hard-block duplicates.
- Approved Excel library: `ClosedXML` (MIT License).
- Approved PDF library: `QuestPDF` (Community License — personal use; set `QuestPDF.Settings.License = LicenseType.Community;`). Always bundle an OFL Arabic TTF font (e.g., Cairo or Amiri) inside the app output directory.