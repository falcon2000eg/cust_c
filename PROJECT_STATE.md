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
- **Testing:** `CustomerIssuesManager.Core.Tests` (xUnit on `net8.0-windows`) — currently **98/98 tests passing**.

## Completed Sprints
1. **Phase 0 — `chore/db-migrate-and-tests`** (Merged to `main`) — Safe EF Core migrations (`SyncExistingSchema`, `PreserveAuditLogsOnCaseDelete`), unified DB path, AuditLogs `SetNull`, xUnit test project.
2. **Phase 1 / Sprint 1 — `feature/subscriber-number`** (Merged to `main`) — Canonical 7x2 `SubscriberNumberFormatter`, live WPF masking (`٠-٩`), non-blocking duplicate warning, slash-insensitive search.
3. **Phase 1 / Sprint 2 — `feature/attachment-copy`** (Merged to `main`) — Managed per-case attachment copying, `AttachmentModeDialog`, `FileSize` recording, safe link/delete handling.
4. **Phase 1 / Sprint 3 — `feature/correspondence-edit`** (Implemented & verified — 98/98 tests passing, 0 errors) — Transactional `UpdateCorrespondenceAsync` with readable Arabic AuditLogs, preserved yearly numbering, fixed `CorrespondenceDialog` clipping (UI P0 #1).

## Next Sprint
- **Phase 1 / Sprint 4 — `feature/backup-restore`**: Transaction-safe SQLite Restore with integrity check, automatic pre-restore safety backup, Windows pool release, and live UI reload without restarting.

## Remaining Roadmap
- **Phase 1 (last sprint):** Sprint 4 (`feature/backup-restore`)
- **Phase 2:** Sprint 5 (`feature/excel-export`), Sprint 6 (`feature/printing`), Sprint 7 (`feature/status-bar`), Sprint 8 (`feature/pdf-reports`)
- **Phase 3:** Sprint 9 (`feature/correspondence-reply-fields`), Sprint 10 (`feature/case-priority`), Sprint 11 (`feature/responsible-employee`)