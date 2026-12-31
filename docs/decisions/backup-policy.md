# Backup, Retention & Log Rotation Policy (`docs/decisions/backup-policy.md`)

**Status:** Approved Policy Spec for Sprint `28A` (`fix/backup-safety-and-lockout`)  
**Related ADR:** `ADR-06` in [`product-decisions.md`](product-decisions.md)  
**Critical Acceptance Tests:** `T1` (Critical Gate), `T2`, `T3`, `T4`, `T5`, `T8`

---

## 1. Atomic Write & Verification Protocol (Mandatory for All Backups)

Every backup operation (automatic or manual, DB-only or full ZIP) MUST execute the following pipeline:

1. **Write to Temporary File:** Create output strictly at `<target>.tmp` inside the destination directory (same volume to guarantee atomic rename).
2. **Flush & Release Handles:** Explicitly flush and close all file streams, ZIP writers, and SQLite connections (`SqliteConnection.BackupDatabase` source/destination) before verification.
3. **Integrity Verification:**
   - **DB-only backup (`.db`):** Open the `.tmp` SQLite file read-only and verify `PRAGMA integrity_check == "ok"`.
   - **Full backup (`.zip`):** Re-open the `.tmp` archive, verify the embedded Manifest and `SHA-256` checksums for the SQLite snapshot and attachments, and confirm zero path-traversal (`Zip-Slip`) entries.
4. **Atomic Commit:** Move/replace `<target>.tmp` → `<target>` atomically only after verification passes.
5. **Failure & Cancellation Safety:** On any exception or cancellation, immediately delete `<target>.tmp`. A failed or cancelled backup MUST **never** hide, corrupt, delete, or overwrite the last valid backup.

---

## 2. Separation of Backup Modes (`DB-Only` vs `Full ZIP`)

- **DB-Only Backup:** Fast, lightweight SQLite snapshot via SQLite Backup API. Used for frequent automatic checkpoints (startup/exit) and quick manual snapshots.
- **Full Backup (ZIP):** Bundles a verified SQLite snapshot + managed `Attachments/` + Manifest (`SHA-256`).
  - **Pre-flight Estimate:** Calculate and report total file count and estimated size before starting.
  - **Responsive Execution:** Support `IProgress<T>` progress reporting and `CancellationToken` cancellation (cancelling cleans up `.tmp`).
  - **Secret Exclusion:** Full backup ZIPs must **never** include external secrets, machine credentials, or out-of-scope sensitive files.

---

## 3. Age-Based Retention & Startup Cadence

- **Daily Tier:** Retain daily valid backups for **30 days**.
- **Weekly Tier:** Retain weekly valid backups for **8 weeks**.
- **Prune Safety:** Retention pruning runs **only after** a new backup has been verified and committed, and must never prune down to zero valid backups.
- **Startup Skip Rule:** Skip automatic startup backup if a valid backup already exists and is newer than **6 hours**.

---

## 4. Graceful Shutdown Rule

- **Remove Hard 15-Second Cutoff:** Do **not** forcibly abort an in-progress exit backup at 15 seconds (which risks partial files or locked handles). Allow the atomic backup operation to finish cleanly with clear user feedback.
- **Change-Aware Exit Backup:** Trigger an automatic exit backup **only if database/data changes occurred** since the last verified backup. Clean read-only sessions exit immediately.

---

## 5. Optional External Secondary Backup Path & Reminder

- Users may optionally configure a **secondary external backup directory** (e.g., external USB drive or network share).
- Copying to the secondary path follows the same `.tmp` → verify → atomic move discipline; unavailability of the external drive must warn cleanly without failing the primary local backup.
- **7-Day Status-Bar Reminder:** When a secondary external backup path is configured and more than **7 days** have elapsed since the last verified external backup, display a clear, non-blocking Arabic reminder in the status bar.

---

## 6. Automatic `Logs/` Rotation

- Application log files under `<DataRootPath>\Logs\` rotate automatically according to a **30/60-day** retention policy (active/recent operational logs retained 30 days; extended diagnostic/crash logs pruned beyond 60 days) to prevent unbounded disk growth while preserving troubleshooting history.
