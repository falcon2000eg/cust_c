# CI Audit & Branch Protection Policy (`docs/decisions/ci-policy.md`)

**Status:** Stage 0 Audit Complete (Read-Only Inspection — No Workflow Files Modified in Stage 0)  
**Audited Workflow:** [`.github/workflows/dotnet-desktop.yml`](../../.github/workflows/dotnet-desktop.yml)  
**Governance Rule:** Per `AGENTS.md`, `.github/workflows/*` must **NOT** be deleted or modified without an approved ADR and dedicated PR.

---

## 1. Current Workflow Inventory & Configuration Audit

The repository contains one GitHub Actions workflow: `.github/workflows/dotnet-desktop.yml`.

### Verified Working Behavior
- Triggers on `push` and `pull_request` targeting `main`.
- Runs on `windows-latest` with `actions/setup-dotnet@v4` (`dotnet-version: 10.0.x`).
- Executes a 2-leg matrix (`Debug`, `Release`) running `dotnet restore`, `dotnet build --no-restore`, and `dotnet test --no-build` against `CustomerIssuesManager.sln`.
- Runs `dotnet publish` and uploads an artifact on the `Release` leg only (preventing v4 duplicate artifact name collisions).

### Configuration Issues Identified During Stage 0 Audit
1. **Outdated Workflow Name & Template Boilerplate (Lines 1–54):**
   - Named `.NET Core Desktop` despite running `.NET 10`.
   - Retains 52 lines of unused MSIX / Windows Application Packaging Project signing comments (`Base64_Encoded_Pfx`, `Pfx_Key`), which do not apply to this Inno Setup + Portable ZIP desktop project.
2. **Unnecessary Build Tool Step (Lines 84–85):**
   - Runs `microsoft/setup-msbuild@v2` even though every subsequent step uses `dotnet` CLI exclusively (adds runner startup overhead for zero benefit).
3. **Unnecessary Full Git History Clone (Lines 75–77):**
   - `actions/checkout@v4` specifies `fetch-depth: 0`, cloning full commit history on every CI run without using Git history or versioning tools.
4. **Publish Drift from Official Release Pipeline (Lines 97–101):**
   - The `Release` leg runs raw `dotnet publish CustomerIssuesManager/CustomerIssuesManager.csproj -c Release -r win-x64 --self-contained true -o ./publish` instead of invoking `packaging/build-release.ps1` (or matching its flags).
   - As a result, CI skips release sanity checks, leaves `.pdb` debug symbols inside `./publish`, and uploads a large `PublishedApp-<run_id>` artifact on **every** push/PR with default 90-day retention.
5. **Missing Security & Efficiency Guardrails:**
   - No explicit top-level `permissions: contents: read` (least-privilege `GITHUB_TOKEN`).
   - No `concurrency:` block (`cancel-in-progress: true` for PR branches) to stop stale runs on rapid pushes.
   - No `workflow_dispatch:` trigger for on-demand verification.
   - No `retention-days` cap (e.g., `7`–`14` days) on temporary CI artifacts.
   - No automated `dotnet ef migrations has-pending-model-changes` drift guard.

---

## 2. Planned CI Hardening (Future Dedicated PR — Not Stage 0)

In a dedicated, approved CI maintenance PR (after Stage 0 and `v1.0.1` stabilization), refine `.github/workflows/dotnet-desktop.yml` to:
1. Rename workflow cleanly (e.g., `.NET 10 WPF CI`) and remove unused MSIX boilerplate comments.
2. Add explicit `permissions: contents: read`, `workflow_dispatch:`, and PR `concurrency:` cancellation.
3. Remove unused `microsoft/setup-msbuild@v2` and drop `fetch-depth: 0` (use default shallow clone).
4. Keep `Debug` + `Release` build & test legs clean and fast; either cap artifact retention (`retention-days: 7`) with `-p:DebugType=none -p:DebugSymbols=false` or align with `packaging/build-release.ps1 -SkipTests -SkipInstaller` on `Release`.
5. Keep stable job/check names so GitHub Branch Protection rules never break.

---

## 3. Plan to Enforce CI as a Required Status Check on `main` (Manual GitHub UI)

Because repository Branch Protection / Rulesets live in GitHub repository settings (outside Git), apply the following manually in **GitHub → Settings → Branches (or Rulesets) → `main`**:

1. **Require a Pull Request before merging** to `main` (block direct pushes to `main`).
2. **Require status checks to pass before merging:**
   - Enable **"Require branches to be up to date before merging"**.
   - Select the active CI checks from `.github/workflows/dotnet-desktop.yml`:
     - `build (Debug)`
     - `build (Release)`
3. **Restrict Tag Mutations:** Protect release tags (`v*`) via a GitHub Tag Ruleset blocking deletion and force-updates (reinforcing the immutable `v1.0.0` baseline).
4. **Do NOT enable auto-deletion of workflows:** Any future CI modification requires an approved PR passing the checks above.
