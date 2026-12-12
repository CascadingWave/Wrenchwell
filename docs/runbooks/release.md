# Runbook: release a Wrenchwell build (C-08, PLT-03 AC5, decision D9)

A release candidate is a commit (its full SHA): there are no tags and the version number is not bumped in Run 2. A
candidate is released only when the release gate passes: a restore test passed for exactly that commit and its
migration list, not older than 30 days, and the dependency and vulnerability scan passed.

## 1. Prepare the candidate
1. Check out the candidate commit on a clean tree (no changes, no untracked files): `git status --porcelain` prints
   nothing. Build it (`dotnet build backend\Wrenchwell.sln`, `npx ng build` in `frontend/`).
2. CI is green for it: `scripts/dev/ci-local.sh` (or `.ps1`) runs the same step list as the manual-dispatch workflow
   ([ci.md](ci.md), C-10). Also run `node tools/schema-doc/gen.mjs --check-only` (exit 1 when `docs/data-dictionary/`
   is stale, PLT-40 AC1).

## 2. Restore test with evidence
1. Take a backup of a test installation (docs/runbooks/restore.md, "Take a backup").
2. Run the restore test into a throwaway database whose name says what it is, and write the evidence:
   ```
   scripts/ops/restore-test-evidence.sh --database <throwaway, for example wrenchwell_restore_test> --from <backup folder> \
     --env-file <target env file> --evidence-dir <evidence folder> --log <log file> [--tools-cmd <cmd>]
   ```
   It runs `scripts/ops/restore.sh --execute --test` (all nine restore steps, the operations register row "restore
   test passed") and only when that passed writes `<evidence folder>/restore-test-<full sha>.json`:
   `kind`, `candidate`, `outcome` (passed), `tested_at` (UTC), `database`, `backup`, `backup_checksum` (SHA-256 of the
   backup's SHA256SUMS) and `migrations` (the release's own list from `Wrenchwell.Tools migrations`). A failed restore
   writes nothing and the script exits with the restore's code.
3. Keep the evidence folder outside the repository, or in `release-evidence/` (ignored by git). Never commit evidence.

## 3. Run the gate
```
scripts/ops/release-gate.sh --evidence-dir <evidence folder> --env-file <test env file> [--max-age-days 30] [--report-dir <folder>] [--package-dir <validation-package-<version> folder>]
# Windows PowerShell: .\scripts\ops\release-gate.ps1 --evidence-dir <evidence folder> -PackageDir <folder>
```
The gate lists the migrations with the build's own `Wrenchwell.Tools` (or `--tools-cmd`); pass `--env-file` of the
test installation so the tool has its settings (the list is the release's own migrations). Checks, in order; the first failure stops with one line:

| Check | Blocked message |
|---|---|
| clean tree | `Working tree not clean` |
| passed evidence for exactly HEAD | `No passed restore test for candidate <sha>` (and `Evidence is for <other sha>, not <sha>` when only another commit's file exists: it is not accepted) |
| same migration list | `Migration list differs from the candidate's` |
| age | `Restore test evidence is older than 30 days` |
| dependency scan (scripts/ops/release-scan.sh, called without `--threshold`, so High and Critical findings without a valid exception in `scripts/ops/vuln-exceptions.txt` block) | `Release scan did not pass` (its report is written to the report folder) |
| validation package (step 6, Run 15 R3, REC-43): only when the release record's `change_list` names a `REC-` or `FDA-` id; `--package-dir` must hold a `SHA256SUMS` that verifies and a `requirements_trace.csv` whose `build_version` equals the release version. Build it first: `node tools/validation-package/build.mjs --release-record backend/src/Wrenchwell.Api/release-record.json --entries docs/requirements/entries --trx <CI TRX folder> --known-issues docs/release/known-issues.md --out <folder>` | `Validation package missing or not for this release` |

Exit 0 `RELEASE GATE PASSED: restore-test-<sha>.json, candidate <sha>, tested <time>`; 1 blocked; 2 usage or tool error
(fail closed: a check that cannot run never passes, for example when the migration list cannot be read).

## 4. After the gate
Publish the build (outside this runbook), keep the evidence file and the scan report with the release record, and note
the candidate SHA in the operations log. Hand the licensee the release notes of the version
([../release/ReleaseNotes_1.0_core.md](../release/ReleaseNotes_1.0_core.md) for core 1.0), including their upgrade notes and owed checks. A new commit needs a new restore test: evidence is bound to one commit.

## Not covered in Run 2
Tags and version numbering, signing the evidence file, a restore test inside CI (the container steps are listed as not
walked), publishing.

Harness: `bash scripts/ops/tests/release-gate.test.sh` (writer and gate, evidence produced by the writer; 19 cases).
