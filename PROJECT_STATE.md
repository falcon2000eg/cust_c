# PROJECT_STATE.md — CustomerIssuesManager (`cust_c`)

- **Last Updated:** 2026-12-25
- **Active Branch:** `main`
- **Build Status:** `dotnet build -c Release` — Succeeded (0 errors, 0 warnings on clean build)
- **Test Status:** `dotnet test -c Release --no-build` — **157 / 157 passing** (0 failed, 0 skipped)
- **Current Phase:** **Phases 0–3 Complete (All 11 Core Sprints Merged to `main`)** — Ready for Final Release / Optional Phase 4 Polish

---

## Workspace & Solution Structure

- **Repo Root:** `C:\Projects\cust_c` (.NET 8 WPF C#, EF Core 8.0.0, SQLite)
- **Read-Only Legacy Reference:** `C:\Projects\cust_test5` (Windows `attrib +R`, remote removed — **never edit or commit**)
- **Projects:**
  - `CustomerIssuesManager` — WPF UI (`net8.0-windows`)
  - `CustomerIssuesManager.Core` — Models, EF Core 8 `AppDbContext`, Services, Migrations, Bundled OFL Fonts (`Assets/Fonts/`)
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
| Phase 2 | Sprint 5 | `feature/excel-export` | Merged | Added `ClosedXML` (`0.105.1`, MIT); `ExportCasesToExcelAsync` (RTL Arabic sheet, `Segoe UI`, styled/frozen header, AutoFilter, safe `AdjustToContents` fallback, `XLDataType.Text` + `@` + `IncludeQuotePrefix`); updated `ExportCasesToCsvAsync` (UTF-8 BOM, formula neutralization before RFC-4180 escaping, `Task.Run`); `.Include(c => c.ModifiedBy)` on `GetAllCasesAsync` & `SearchCasesAsync`; extracted `CaseFilterHelper`; unified sidebar filters, fixed `UpdateCasesList` filter reset & `SelectCase` `try/finally` unhooking, wired `AdvancedSearchWindow` results (`_advancedSearchResults`), direct `CasesListBox.Items.OfType<Case>()` snapshot, `IOException` file-lock handling, `CaseExportTests` | 126 / 126 |
| Phase 2 | Sprint 6 | `feature/printing` | Merged | Replaced temp-file `Process.Start("print")` + `Task.Delay(5000)` hack with native RTL WPF `FlowDocument` printing (zero new NuGet packages); added `PrintStatus`, `PrintResult`, internal `IDocumentPrinter` / `WpfDocumentPrinter` (`Local` + `Connections` queue checks, `PrintingCanceledException` / `ERROR_CANCELLED` -> `Cancelled`, `IOException` handling); RTL `FlowDocument` builders (`ar-EG`, `Segoe UI`, `IsHyphenationEnabled = false`, star-width tables, `KeepWithNext` headings, LTR `Span` isolation); upgraded `PrintPreviewWindow` to `FlowDocumentScrollViewer` (`50%`–`250%` zoom & async `try/finally` printing); updated `MainWindow` (`LoadFullCaseForPrintAsync` before `ShowDialog()`, filtered list printing via `GetCurrentlyDisplayedCases()`); added `<InternalsVisibleTo>` and 10 STA tests in `PrintServiceTests` | 136 / 136 |
| Phase 2 | Sprint 7 | `feature/status-bar` | Merged | Refined RTL `StatusBar` in `MainWindow.xaml` (2-column `Grid` `*`/`Auto`, `CharacterEllipsis`, `NoWrap`, zero English text, bottom-anchored across resizes); added null-safe & `Dispatcher`-safe `SetStatus` / `UpdateCasesCount` helpers; wired zero-query live filtered count across load, sidebar filters, quick search, sort, `AdvancedSearchWindow`, and restore; wired post-validation/post-confirmation Egyptian Arabic transitions (`جاهز`, `جاري التحميل...`, `جاري الحفظ...`, `تم الحفظ`, `تمت الإضافة`, `جاري الحذف...`, `تم الحذف`) with `completionStatus` preservation on reload | 136 / 136 |
| Phase 2 | Sprint 8 | `feature/pdf-reports` | Merged | Added `QuestPDF` (`2026.9.2`, Community License, `ThrowOnMissingTextGlyphs = false`); bundled static OFL Arabic+Latin TTF fonts (`Cairo-Regular.ttf`, `Cairo-Bold.ttf`, `OFL.txt`) under `CustomerIssuesManager.Core/Assets/Fonts/` (`CopyToOutputDirectory=PreserveNewest`, one-time `FontManager.RegisterFontFromStream` from `AppContext.BaseDirectory`); added `IPdfReportService` & `PdfReportService` with 3 RTL Arabic builders (Single Case A4 portrait, Filtered Issues Summary A4 landscape, Correspondence Report A4 landscape, restoring PDF export removed in `../cust_test5/reports_utils.py:4`); added `GetAllCorrespondencesAsync()`; wired DI (`App.xaml.cs`) and `SaveFileDialog` + `IOException` handling in `MainWindow` & `DashboardWindow`; added 9 tests in `PdfReportServiceTests` | 145 / 145 |
| Phase 3 | Sprint 9 | `feature/correspondence-reply-fields` | Merged | Added 5 nullable reply/tracking fields (`Receiver`, `Subject`, `DateReceived`, `ResponseContent`, `ResponseDate`) to `Correspondence`; new EF Core 8 migration `20261225135033_AddCorrespondenceReplyFields` (5 nullable `AddColumn`, `ProductVersion = "8.0.0"`); updated `CaseService` (`AddCorrespondenceAsync`, `UpdateCorrespondenceAsync` AuditLog & preserved yearly numbering, null-safe text search across `Subject`/`Receiver`/`ResponseContent` + `MessageContent`, text report), `PrintService`, and `PdfReportService` (omitting null/`DateTime.MinValue` fields cleanly, LTR date isolation); updated `CorrespondenceDialog` (`ScrollViewer` with pinned bottom action bar) and `MainWindow` (`CorrespondencesDataGrid` with horizontal scroll); expanded migration, edit, print & PDF tests | 148 / 148 |
| Phase 3 | Sprint 10 | `feature/case-priority` | Merged | Added shared `CasePriorities` (`عادية`, `متوسطة`, `عاجلة`, default `متوسطة`, `Normalize`, `GetSortOrder`) and `Case.Priority` (`HasDefaultValue("متوسطة")`); new EF Core 8 migration `20261225140815_AddCasePriority` (`ProductVersion = "8.0.0"`); updated `CaseFilterHelper`, `CaseService` (conditional `"تغيير الأولوية"` `AuditLog`, 12-column CSV/Excel export), `PdfReportService`, and `PrintService`; added `PriorityToColorConverter` (frozen brushes), sidebar `PriorityFilterComboBox`, case card priority pills, `PriorityComboBox` (`try/finally` event unhooking) & priority sort in `MainWindow`, `PriorityComboBox` in `CaseDetailWindow`, and `الأولوية` column in `AllCasesWindow`; added `CasePriorityTests` and updated export/migration/print tests | 152 / 152 |
| Phase 3 | Sprint 11 | `feature/responsible-employee` | Merged | Added nullable `Case.ResponsibleEmployeeId` / `ResponsibleEmployee` & `Employee.ResponsibleCases` configured with `DeleteBehavior.SetNull` (never Cascade); new EF Core 8 migration `20261225142236_AddResponsibleEmployee` (`nullable: true`, `IX_Cases_ResponsibleEmployeeId`, `ReferentialAction.SetNull`, `ProductVersion = "8.0.0"`); updated `CaseService` (`.Include(c => c.ResponsibleEmployee)` across all 7 queries, safe FK/navigation sync, conditional `"تغيير الموظف المسؤول"` `AuditLog`, 13-column CSV/Excel export), `CaseFilterHelper` (`غير محدد` sentinel), `PdfReportService`, and `PrintService`; added `EmployeePickerOption` (preserving inactive employees as `"{Name} (غير نشط)"`); updated `MainWindow` (2×2 `بيانات الموظفين` grid, `ResponsibleEmployeeComboBox` & `ResponsibleEmployeeFilterComboBox` with `try/finally` guards), `CaseDetailWindow` (`IEmployeeService` DI + picker, 1366×768-safe height), `AllCasesWindow`, and `DashboardWindow`; added `ResponsibleEmployeeTests` (incl. real SQLite `PRAGMA foreign_keys = ON` hard-delete `ON DELETE SET NULL`) & updated migration (`PRAGMA foreign_key_check = 0`), 13-column export, and 9-column print tests | **157 / 157** |

---

## Database Migrations Timeline (`CustomerIssuesManager.Core/Migrations/`)

All migrations target EF Core `8.0.0` (`ProductVersion = "8.0.0"` in every `.Designer.cs` and `AppDbContextModelSnapshot.cs`):

1. `20261225094941_SyncExistingSchema`
2. `20261225095138_PreserveAuditLogsOnCaseDelete` (`AuditLogs.CaseId` nullable, `SetNull`)
3. `20261225135033_AddCorrespondenceReplyFields` (`Correspondences`: 5 nullable reply/tracking columns)
4. `20261225140815_AddCasePriority` (`Cases.Priority`, default `'متوسطة'`)
5. `20261225142236_AddResponsibleEmployee` (`Cases.ResponsibleEmployeeId`, nullable FK, `SetNull`)

---

## Next Optional Steps

- [ ] **Final Release & Publish (`v1.0.0`):** End-to-end smoke test on a copy of the production SQLite DB, build/publish a clean Release folder (verifying `Assets\Fonts\` and runtime binaries), and tag `v1.0.0` in Git.
- [ ] **Phase 4 (Optional Polish & Cleanup):** Review remaining optional items from the 61-item inventory (UI refinements, code-review cleanup items, or new feature requests based on daily production usage).

---

## Locked Architectural Rules & Guardrails

1. **Git Workflow:** Strict sequential branching from `main` (never start a new branch before the previous one is manually tested and merged into `main`).
2. **Database & Migrations:** Never edit existing migrations. Every schema change must be a new EF Core migration with nullable columns or safe defaults. Verify `ProductVersion` stays `8.0.0` in new migrations and `AppDbContextModelSnapshot.cs` (global `dotnet-ef` on machine is `9.0.7`).
3. **Approved NuGet Packages:** `ClosedXML` (`0.105.1`, MIT), `QuestPDF` (`2026.9.2`, Community License — `QuestPDF.Settings.License = LicenseType.Community;`), xUnit packages in Tests project only.
4. **Data & Legacy Safety:** Preserve legacy non-conforming `SubscriberNumber` rows verbatim unless edited; never invent meanings for the 7 two-digit groups. Existing rows must migrate and open cleanly with null/default values for newly added columns.
5. **Localization:** All user-facing UI labels, dialogs, warnings, and errors in clear Egyptian Arabic.
6. **Repo Hygiene:** Never touch `../cust_test5/` or `.github/workflows`. Never stage or commit `*.db`, `*.db-wal`, `*.db-shm`, `Backups/`, `Attachments/`, `settings.json`, or stray log files (`task-*.log`, `output.txt`).
7. **Verification Split:** Antigravity verifies via `dotnet build -c Release`, `dotnet test`, and code inspection; manual WPF UI/Excel/printer/PDF/migration checks are performed locally before merging.