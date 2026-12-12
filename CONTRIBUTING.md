# Contributing to Wrenchwell

Thanks for your interest. Wrenchwell is source-available under the Functional Source License ([LICENSE](LICENSE)).

## Before you start
- Open an issue to discuss a change before a large pull request.
- Security problems: do not open a public issue. Follow [docs/security/responsible-disclosure.md](docs/security/responsible-disclosure.md).
- Pull requests need a signed contributor agreement (CLA) so CascadingWave can keep offering the software under FSL and
  its future Apache 2.0 license. The CLA text is pending counsel review and will be added before the first outside pull
  request is accepted. Until then, pull requests are not merged.

## How to build and test
- Backend: `dotnet build backend/Wrenchwell.sln`; tests under `backend/tests/` (Unit, Integration, Structural).
- Frontend: `cd frontend && npm ci && npx ng test --watch=false`.
- Install and run: [docs/install/README.md](docs/install/README.md).
- The CI step list is `scripts/ci/steps.txt`; run it locally with `scripts/dev/ci-local.sh` (or `.ps1`).

## Standards
- Follow the existing module layout (`backend/src/Wrenchwell.Modules.*`) and the rules in `docs/podium/`.
- Every change needs tests and must keep the structural tests green.
- Third-party packages: record the licence in [docs/licence-register.md](docs/licence-register.md) before adding one.
  No paid library or service.
