# PROJECT_STATE.md — cust_c Completion Roadmap

**Last Updated:** 2026-12-25
**Workspace:** `C:\Projects\cust_c` (read-only Python ref: `C:\Projects\cust_test5`)
**Execution Setup:** Antigravity IDE (Neon High, Request Review mode) + Plan-First Gate

## Locked Decisions
- **Duplicate SubscriberNumber:** Non-blocking Egyptian Arabic warning showing matching count/details; allow saving if confirmed.
- **Excel Export:** `ClosedXML` (MIT License) + formula injection protection (`=`, `+`, `-`, `@`).
- **PDF Reports:** `QuestPDF` (Community License — personal use) + bundled OFL Arabic TTF font (Cairo or Amiri).
- **Printing:** Native WPF `FlowDocument` + `PrintDialog` (RTL Arabic, zero extra NuGet packages).
- **Database:** Unified path via `DatabasePathResolver` (`AppContext.BaseDirectory`), guarded `DatabaseMigrationService` with mandatory pre-migration SQLite online backup, `DeleteBehavior.SetNull` on `AuditLogs.CaseId`.
- **Testing:** `CustomerIssuesManager.Core.Tests` (xUnit on `net8.0-windows`) — currently **74/74 tests passing**.

## Completed Sprints
1. **Phase 0 — `chore/db-migrate-and-tests`** (Merged to `main`, commit `a073db4`)
   - Unified DB path, safe SQLite backup & migration bootstrapper, fixed `AuditLogs` cascade delete, created xUnit test project.
   - Migrations added: `20261225094941_SyncExistingSchema`, `20261225095138_PreserveAuditLogsOnCaseDelete`.
2. **Phase 1 / Sprint 1 — `feature/subscriber-number`** (Implemented & verified — 74/74 tests passing, 0 errors)
   - Canonical 7x2 `SubscriberNumberFormatter`, live WPF masking (`٠-٩` support, caret preservation), non-blocking duplicate confirmation, unchanged-legacy edit protection, slash-insensitive search across all screens.
   - Schema change: None.

## Next Sprint
- **Phase 1 / Sprint 2 — `feature/attachment-copy`**: Copy attachments to per-case folder via `IFileManagerService.CopyFileToCaseFolder` + populate `Attachment.FileSize`.

## Remaining Roadmap
- **Phase 1:** Sprint 2 (`feature/attachment-copy`), Sprint 3 (`feature/correspondence-edit`), Sprint 4 (`feature/backup-restore`)
- **Phase 2:** Sprint 5 (`feature/excel-export`), Sprint 6 (`feature/printing`), Sprint 7 (`feature/status-bar`), Sprint 8 (`feature/pdf-reports`)
- **Phase 3:** Sprint 9 (`feature/correspondence-reply-fields`), Sprint 10 (`feature/case-priority`), Sprint 11 (`feature/responsible-employee`)