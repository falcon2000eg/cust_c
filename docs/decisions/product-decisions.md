# Product & Architecture Decision Records (`cust_c`)

**Status:** Active Post-`v1.0.0` Governance  
**Effective Date:** 2026-12-31  
**Baseline:** Tag `v1.0.0` (`d46dfdd`, immutable historical baseline)

---

## ADR-01: Locked Arabic UI Terminology, Date Formatting & Semantic Colors
- **Status:** Accepted (Locked)
- **Context:** The post-`v1.0.0` UI audit (`122` screenshots + `cust_c-ui-review.md`) found inconsistent Arabic terms («قضية», «مشكلة», «حالة», «شكوى») used interchangeably for the same record, occasional leftover English (`Select a date`), technical strings in titles (`WCAG AA`), inconsistent date formats, and red styling applied to non-destructive Close/Exit buttons.
- **Decision:**
  1. Always use **«شكوى / شكاوى / موضوع الشكوى»** for the complaint record across all UI labels, dialogs, headers, and exported documents. Never interchange «قضية», «مشكلة», or «حالة» to mean the record.
  2. Reserve **«حالة»** strictly for workflow status (e.g., جديدة، قيد المعالجة، مغلقة).
  3. Explicitly distinguish **«عنوان السكن»** (residential address) from **«موضوع الشكوى»** (complaint subject).
  4. Use clear, formal Arabic everywhere; zero untranslated English watermarks or technical jargon/acronyms in user-facing titles.
  5. Display dates uniformly as `yyyy/MM/dd` via UI formatters/converters only — never alter underlying SQLite storage, sorting, or parsing.
  6. Enforce semantic colors: red is reserved strictly for destructive actions (e.g., permanent delete), never for Exit, Close, or Cancel.
- **Consequences:** Implemented in Sprint `28B` (`v1.0.1`) and enforced on all subsequent PRs via `AGENTS.md`.

---

## ADR-02: No Database-Level Encryption (`SQLCipher` Excluded)
- **Status:** Accepted (Locked Exclusion)
- **Context:** Customer Issues Manager runs as a single-machine local SQLite desktop application with local backup/restore and standard Windows user deployment.
- **Decision:** Do **NOT** introduce database-level encryption (`SQLCipher` or custom SQLite encryption wrappers).
- **Rationale:**
  - Embedded app-level encryption keys on a local desktop provide limited security theater while adding major operational risks (permanent data loss if keys are forgotten, broken standard SQLite diagnostics/recovery tools, native binary packaging complexity, and backup/restore fragility).
  - Data-at-rest protection on Windows is achieved reliably via OS-level controls: dedicated Windows user accounts per operator, strict NTFS permissions on `%LocalAppData%\CustomerIssuesManager\`, and full-disk encryption (**BitLocker**).
- **Consequences:** Database remains standard SQLite (`Microsoft.Data.Sqlite`). Operational deployment guidance documents Windows accounts + NTFS + BitLocker.

---

## ADR-03: No Dark Mode
- **Status:** Accepted (Locked Exclusion)
- **Context:** The application is a high-density Arabic data-entry and utility office tool used under standard office lighting, where visual clarity, print/document parity, and consistent high-contrast readability are critical.
- **Decision:** Do **NOT** implement Dark Mode. Maintain a single, clean, high-contrast light Arabic theme (`AppTheme.xaml`). Remove any leftover Dark Mode UI toggles or placeholders in Sprint `28B`.
- **Rationale:** Supporting two themes doubles XAML visual QA across `1024×768`–`1920×1080` and `100%`–`150%` DPI without adding core business value to utility complaint operations.
- **Consequences:** All styling effort concentrates on typography hierarchy, contrast, vector icons, and RTL layout clarity in the single light theme.

---

## ADR-04: License Transition to Apache License 2.0 + `NOTICE`
- **Status:** Accepted (Effective Post-`v1.0.0`)
- **Context:** Tag `v1.0.0` (`d46dfdd`) was released under MIT. To provide clearer patent grant terms, explicit attribution via `NOTICE`, and disciplined third-party license governance for post-`v1.0.0` releases, the repository is transitioning to `Apache-2.0`.
- **Decision:**
  1. Replace root `LICENSE` with the full verbatim **Apache License, Version 2.0**.
  2. Maintain root `NOTICE` (`Copyright 2026 Mostafa Esmail`) disclosing all bundled and planned third-party components and licenses.
  3. Treat Tag `v1.0.0` as immutable and historically unchanged; `Apache-2.0` applies to commits and releases after `v1.0.0`.
  4. Require explicit approval for every new NuGet package, documenting **name**, **license**, **Apache-2.0 compatibility**, and **justification**.
  5. Clearly disclose the **QuestPDF Community License** commercial-revenue compliance condition in `NOTICE` and `README.md`.
- **Consequences:** Clear legal posture and transparent attribution for all contributors and institutional users.

---

## ADR-05: Editable Outputs Strategy (Word & Excel First; PDF & Print Retained)
- **Status:** Accepted
- **Context:** Utility complaint staff frequently need to edit exported complaint cards, official correspondence letters, and management reports in Microsoft Office before formal submission, while still needing immutable PDF archiving and direct printing.
- **Decision:**
  1. Standardize **Excel (`.xlsx` via `ClosedXML`, MIT)** and **Word (`.docx` via `DocumentFormat.OpenXml`, MIT, with full Arabic RTL XML: `BiDi`, `RightToLeftText`, `BiDiVisual`)** as the primary editable document outputs (Sprint `30A`).
  2. Retain existing **PDF (`QuestPDF`, Community License + bundled Cairo OFL TTF fonts)** and native **WPF `FlowDocument`** printing for archiving and direct printing without expanding PDF-only features.
  3. Strictly preserve CSV/Excel formula-injection protection (`=`, `+`, `-`, `@`).
- **Consequences:** Staff get editable Arabic RTL `.docx` templates, 1-click complaint dossiers, and KPI Excel workbooks without increasing dependency on PDF-only layouts or triggering commercial PDF licensing expansion.

---

## ADR-06: Backup Safety, Retention, External Secondary Path & Log Rotation
- **Status:** Accepted
- **Context:** Backup durability is mission-critical for a local SQLite desktop system. Post-`v1.0.0` review identified risks around non-atomic writes, hard 15-second shutdown cutoffs, missing separation between DB-only and full backups, and unbounded log/backup growth.
- **Decision:** Adopt the formal backup, retention, graceful shutdown, external secondary path (with 7-day reminder), and `Logs/` rotation policy specified in [`docs/decisions/backup-policy.md`](backup-policy.md).
- **Consequences:** Enforced via `AGENTS.md` and implemented in Sprint `28A` (`fix/backup-safety-and-lockout`) with Critical Release Gate `T1`.

---

## ADR-07: Benchmark-First Performance Optimization
- **Status:** Accepted
- **Context:** Speculative optimizations add complexity and risk subtle regressions in search, sorting, and Arabic text handling without guaranteeing real-world latency gains.
- **Decision:** All performance work (Sprint `30C`) must be preceded by a reproducible **20,000-complaint benchmark** (`cold` and `warm` measurements) against a deterministic dataset (`test-baseline-20k`). Optimizations (lightweight projections, SQL filter counters, indexed normalized Arabic column or `FTS5` + SQL JOIN for correspondences, streaming export `>10k` rows, evaluating the `1.2s` startup delay) are merged **only** when before/after measurements prove a meaningful gain with zero behavioral regressions.
- **Consequences:** Keeps Core queries clean, testable, and verifiable (`T28`).
