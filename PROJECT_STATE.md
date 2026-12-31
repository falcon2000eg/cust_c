# PROJECT_STATE.md — Customer Issues Manager (`cust_c`)

> **Single Source of Truth** for live project metrics, release baseline, and active phase state.

- **Last Updated:** 2026-12-31
- **Repository:** `falcon2000eg/cust_c`
- **Immutable Historical Baseline:** `v1.0.0` (Tag `d46dfdd`)
- **Current Published Release:** `v1.0.1` (Live as Latest on GitHub)
- **Active Development Branch:** `main` (next branch: `docs/user-guide-v1.0.1`)
- **Target Stack:** `.NET 10` (`net10.0-windows`) / WPF / `EF Core 10` / `SQLite`
- **License:** `Apache-2.0` + `NOTICE` (post-`v1.0.0`)

## Verified Release Metrics (`v1.0.1`)
- **Automated Tests:** 361 / 361 passing (`CustomerIssuesManager.Core.Tests`)
- **EF Core Migrations:** 17 migrations (latest: `20261231095806_AddPersistentLoginLockout`)
- **Published Artifacts (`v1.0.1`):**
  - `CustomerIssuesManager-v1.0.1-win-x64-portable.zip` (`SHA-256: 0a1c5b719b0756f1df456ab7d4c4a047d8fb1817f0ca0506ad309ed3036e9fe5`)
  - `CustomerIssuesManager-v1.0.1-win-x64-Setup.exe` (`SHA-256: 2a64077187c5f062cf02f4005f310c1027191b0dceb42fc244e7a504659a83f6`)
  - `SHA256SUMS.txt`

## Completed & Next Milestones
- **Completed:** Stage 0 (Governance, Apache-2.0, ADRs), Stage 1 (`Sprint 28A` Backup Safety & Persistent Lockout + `Sprint 28B` UI/UX & «شكوى» Terminology + `v1.0.1` Release).
- **Current Stage:** **Stage 2 (`docs/user-guide-v1.0.1`)** — Arabic User Guide (`docs/user-guide.md`, `.docx`, `.pdf`) + updated `README.md` screenshots matching `v1.0.1`.
- **Upcoming:** Stage 3 (`v1.1` — `Sprint 29A/29B` Core/`CaseService`/`MainWindow` refactor + `docs/architecture.md`) -> Stage 4 (`v1.2` — Word/Excel outputs, daily UX/maintenance, 20k benchmark) -> Stage 5 (`v1.3+` — Timeline, SLA, Bulk Actions, Excel Import).