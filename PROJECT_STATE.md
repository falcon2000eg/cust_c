# PROJECT_STATE.md — CustomerIssuesManager (`cust_c`)

- **Last Updated:** 2026-12-25
- **Active Branch:** `main`
- **Build Status:** `dotnet build -c Release` — Succeeded (0 errors)
- **Test Status:** `dotnet test -c Release --no-build` — **136 / 136 passing** (0 failed, 0 skipped)
- **Current Phase:** Phase 2 — Reports & UI (Sprint 7 complete; next: Sprint 8 `feature/pdf-reports`)

---

## Workspace & Solution Structure

- **Repo Root:** `C:\Projects\cust_c` (.NET 8 WPF C#, EF Core 8.0.0, SQLite)
- **Read-Only Legacy Reference:** `C:\Projects\cust_test5` (Windows `attrib +R`, remote removed — **never edit or commit**)
- **Projects:**
  - `CustomerIssuesManager` — WPF UI (`net8.0-windows`)
  - `CustomerIssuesManager.Core` — Models, EF Core 8 `AppDbContext`, Services, Migrations
  - `CustomerIssuesManager.Core.Tests` — xUnit test suite (`net8.0-windows`, WPF enabled for STA print tests)

---

## Completed & Merged Sprints (`main`)

| Phase | Sprint | Branch | Status | Highlights | Tests |
|---|---|---|---|---|---|
| Phase 0 | Foundation | `chore/db-migrate-and-tests` | Merged | `DatabasePathResolver` (`AppContext.BaseDirectory`), `DatabaseMigrationService` (pre-migration SQLite Backup API before `MigrateAsync()`), migrations `20261225094941_SyncExistingSchema` & `20261225095138_PreserveAuditLogsOnCaseDelete` (`AuditLogs.CaseId` nullable + `DeleteBehavior.SetNull`), initial xUnit project | 6 / 6 |
| Phase 1 | Sprint 1 | `feature/subscriber-number` | Merged | `SubscriberNumberFormatter` (canonical 14 digits `XX/XX/XX/XX/XX/XX/XX`, Arabic digit normalization, legacy non-conforming preservation, no invented group labels), `SubscriberNumberInputHelper`, `SubscriberNumberDisplayConverter`, non-blocking Egyptian Arabic duplicate warning, `SubscriberNumberTests` | 74 / 74 |
| Phase 1 | Sprint 2 | `feature/attachment-copy` | Merged | `AttachmentModeDialog`, `Attachment.FormattedFileSize`, hardened `FileManagerService` (collision-safe copies, safe `DeleteManagedFile` for managed paths, `AppContext.BaseDirectory` resolution), `MainWindow` attachment flow, `FileManagerServiceTests` | 95 / 95 |
| Phase 1 | Sprint 3 | `feature/correspondence-edit` | Merged | `UpdateCorrespondenceAsync` with `AuditLog` & `YearlySequenceNumber` preservation, `CorrespondenceDialog` clipping fix, edit support & audit-log view stability fixes, `CorrespondenceEditTests` | 98 / 98 |
| Phase 1 | Sprint 4 | `feature/backup-restore` | Merged | Safe SQLite Backup API backup/restore, `SqliteConnection.ClearAllPools()` before file swap, clean UI reload after restore | 107 / 107 |
| Phase 2 | Sprint 5 | `feature/excel-export` | Merged | Added `ClosedXML` (`0.105.1`, MIT); `ExportCasesToExcelAsync` (RTL Arabic sheet, `Segoe UI`, styled/frozen header, AutoFilter, safe `AdjustToContents` fallback, `XLDataType.Text` + `@` + `IncludeQuotePrefix`); updated `ExportCasesToCsvAsync` (11 columns matching Excel, UTF-8 BOM, formula neutralization before RFC-4180 escaping, `Task.Run`); added `.Include(c => c.ModifiedBy)` to `GetAllCasesAsync` & `SearchCasesAsync`; extracted `CaseFilterHelper`; unified sidebar filters, fixed `UpdateCasesList` filter reset & `SelectCase` `try/finally` unhooking, wired `AdvancedSearchWindow` results (`_advancedSearchResults`), direct `CasesListBox.Items.OfType<Case>()` export snapshot, `IOException` file-lock handling, `CaseExportTests` | 126 / 126 |
| Phase 2 | Sprint 6 | `feature/printing` | Merged | Replaced temp-file `Process.Start("print")` + `Task.Delay(5000)` hack with native RTL WPF `FlowDocument` printing (zero new NuGet packages); added `PrintStatus`, `PrintResult`, internal `IDocumentPrinter` / `WpfDocumentPrinter` (`Local` + `Connections` queue checks, `PrintingCanceledException` / `ERROR_CANCELLED` -> `Cancelled`, `IOException` handling); RTL `FlowDocument` builders (`ar-EG`, `Segoe UI`, `IsHyphenationEnabled = false`, star-width tables, `KeepWithNext` headings, LTR `Span` isolation for `SubscriberNumberFormatter`/dates/phones/`YearlySequenceNumber`); upgraded `PrintPreviewWindow` to `FlowDocumentScrollViewer` with `50%`–`250%` zoom & async `try/finally` printing; updated `MainWindow` (`LoadFullCaseForPrintAsync` before `ShowDialog()`, filtered list printing via `GetCurrentlyDisplayedCases()`); added `<InternalsVisibleTo>` and 10 STA-thread tests in `PrintServiceTests` | 136 / 136 |
| Phase 2 | Sprint 7 | `feature/status-bar` | Merged | Refined RTL `StatusBar` in `MainWindow.xaml` (2-column `Grid` `*`/`Auto` with `CharacterEllipsis`, `NoWrap`, zero English text, bottom-anchored across resizes); added null-safe & `Dispatcher`-safe `SetStatus` / `UpdateCasesCount` helpers in `MainWindow.xaml.cs`; wired zero-query live filtered count across load, sidebar filters, quick search, sort, `AdvancedSearchWindow`, and restore; wired post-validation/post-confirmation Egyptian Arabic transitions (`جاهز`, `جاري التحميل...`, `جاري الحفظ...`, `تم الحفظ`, `تمت الإضافة`, `جاري الحذف...`, `تم الحذف`) with `completionStatus` preservation on reload | **136 / 136** |

---

## Remaining Roadmap

### Phase 2 — Reports & UI
- [ ] **Sprint 8 (`feature/pdf-reports`)** — `QuestPDF` (Community License) + bundled OFL Arabic TTF font (Cairo or Amiri) for 3 RTL Arabic PDF reports (Single Case, Filtered Issues Summary, Correspondence).

### Phase 3 — Schema Extensions (New EF Core 8 Migrations)
- [ ] **Sprint 9 (`feature/correspondence-reply-fields`)** — Add correspondence reply tracking columns.
- [ ] **Sprint 10 (`feature/case-priority`)** — Add case priority field & filtering/display.
- [ ] **Sprint 11 (`feature/responsible-employee`)** — Add responsible employee FK (`DeleteBehavior.SetNull`).

---

## Locked Architectural Rules & Guardrails

1. **Git Workflow:** Strict sequential branching from `main` (never start Sprint N+1 before Sprint N is manually tested and merged into `main`).
2. **Database & Migrations:** Never edit existing migrations. Every schema change must be a new EF Core migration with nullable columns or safe defaults. Verify `ProductVersion` stays `8.0.0` in migrations and `AppDbContextModelSnapshot.cs` (global `dotnet-ef` on machine is `9.0.7`).
3. **Approved NuGet Packages:** `ClosedXML` (MIT — installed `0.105.1`), `QuestPDF` (Community License, personal use, set `QuestPDF.Settings.License = LicenseType.Community;` — planned Sprint 8), xUnit packages in Tests project only.
4. **Data & Legacy Safety:** Preserve legacy non-conforming `SubscriberNumber` rows verbatim unless edited; never invent meanings for the 7 two-digit groups.
5. **Localization:** All user-facing UI labels, dialogs, warnings, and errors in clear Egyptian Arabic.
6. **Repo Hygiene:** Never touch `../cust_test5/` or `.github/workflows`. Never stage or commit `*.db`, `*.db-wal`, `*.db-shm`, `Backups/`, `Attachments/`, `settings.json`, or stray log files.
7. **Verification Split:** Antigravity verifies via `dotnet build -c Release`, `dotnet test`, and code inspection; manual WPF UI/Excel/printer/PDF checks are performed locally before merging.