# Runbook: continuous integration (C-10, PLT-10 AC5, decision D11)

One ordered step list, `scripts/ci/steps.txt`, is the build and test procedure. Two runners read it:
- `.github/workflows/ci.yml` (GitHub Actions, ubuntu-latest, a `postgres:18` service on host port 5435). In Run 2 it
  is **manual dispatch only** (`workflow_dispatch`): it has never been run, and nothing is spent until the Orchestrator
  enables it.
- `scripts/dev/ci-local.sh` and `scripts/dev/ci-local.ps1` on a developer machine (Git Bash; the `.ps1` finds Git Bash,
  not the WSL `bash.exe`).

Both call `bash scripts/ci/run-steps.sh scripts/ci/steps.txt`, which prints one line per step (PASS/FAIL, seconds),
stops at the first failure ("CI FAILED at step <id>", exit 1) or ends "CI PASSED", and writes `ci-result.json`.

## Steps
restore, build-backend, test-unit, test-structural, test-integration (all but the isolation classes), test-isolation
(`FullyQualifiedName~Isolation`), isolation-negative-controls (NC1 and NC2 ran and passed in the isolation result:
`scripts/ci/check-negative-controls.sh`), frontend-install, frontend-build, frontend-test, release-scan-harness,
release-gate-harness, newer-backup-refusal (C-09, no database), egress-scan. E2E stays manual against a live stack.

## Run it locally
```
scripts/dev/ci-local.sh --db-name <run-scoped name> --secrets-dir <folder with ww_owner.pw ww_app.pw ww_operator.pw> \
  --super-password-file <file> --files-root <folder under a dev_scratch folder> --keys-dir <folder> --results <ci-result.json>
```
No value has a default (D04). The test suite uses `<db-name>_test` and recreates only that database; port 5435.

## What enabling the workflow on GitHub needs (for the Orchestrator)
- Check the organization's Actions free minutes and spending limit (a private repository on the Free plan; not checked
  in Run 2: no `gh api` call to the billing or Actions settings was made).
- Then add `push` and `pull_request` (to `main`) under `on:`; keep the actions pinned by commit SHA.
- The job needs no repository secret: the database passwords are generated per run for the job's own throwaway
  service container.
- Linux behaviour of the suites is unproven until the first run (the suites were proven on Windows only).
