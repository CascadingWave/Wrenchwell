# Wrenchwell library currency and support status (PLT-25 AC3)

**Date of this check:** 2026-10-31 (round R6, builder R6b). **Method:** offline only. Versions in use are read from the
repository (`backend/global.json`, `backend/Directory.Packages.props`, `frontend/package.json`, `frontend/package-lock.json`,
`docs/podium/stack-rules.md` sections 1 and 6). Support dates come from the vendors' published lifecycle policies as
already recorded in this repository (Angular, checked online on 2026-10-30, see `docs/licence-register.md`) or from the
vendors' well-known standing policies (for example ".NET LTS releases are supported for three years"). Anything that
could not be confirmed without a network call is marked **not verified offline**. Nothing here was fetched from the
internet for this check. The release step re-runs this check (PLT-25 AC3) and lists any end-of-life or unsupported
version in the release report.

Status words: **supported** (inside the vendor's support window), **near end** (support ends within 12 months of this
check), **end of life**, **not verified offline**.

## Platform

| Component | Version in use | Where recorded | Support / end of life | Status |
|---|---|---|---|---|
| .NET SDK | 10.0.403 (`rollForward: latestFeature`) | `backend/global.json` | .NET 10 is a Long Term Support release (November 2025); Microsoft supports LTS releases for 3 years, to about November 2028 | supported |
| .NET runtime and ASP.NET Core runtime | 10.0.14 (security servicing release of 2026-10-25) | `docs/podium/stack-rules.md` section 6; `docs/licence-register.md` | as .NET 10 (to about November 2028); stay on the latest monthly patch | supported |
| EF Core (Microsoft.EntityFrameworkCore, .Relational) | 10.0.14 | `backend/Directory.Packages.props` | EF Core 10 is LTS and follows the .NET 10 support window (to about November 2028) | supported |
| PostgreSQL server | 18 (stack rules require 18.6 or later); exact minor of the packaged image is set by the packaging step | `docs/podium/stack-rules.md` section 2 | PostgreSQL community policy: each major version is supported for 5 years; 18 (released September 2025) to about November 2030. Minor releases quarterly; run the latest minor | supported (exact minor in the shipped image: integrator to record) |
| Npgsql | 10.0.3 | `backend/Directory.Packages.props` | Npgsql majors track .NET majors; the 10.x line is the current line for .NET 10. A formal end date is not published as a fixed policy | supported as current line; end date not verified offline |
| Npgsql.EntityFrameworkCore.PostgreSQL | 10.0.3 | `backend/Directory.Packages.props` | tracks EF Core 10 | supported as current line; end date not verified offline |
| Node.js (static server `scripts/serve-static.mjs`, build tooling) | v24.15.0 on the build host | `docs/podium/stack-rules.md` section 6 | Node 24 is an LTS line (LTS from October 2025); Node.js end of life for 24 is April 2028 | supported |
| Angular (core, common, compiler, forms, platform-browser, router) | 22.2.4 (declared ^22.2.0) | `frontend/package-lock.json` | confirmed 2026-10-30 against angular.dev: 22 active support to 2027-06, LTS to 2028-06 | supported |
| Angular Material, CDK | 22.2.5 | `frontend/package-lock.json` | same window as Angular 22 | supported |
| Angular CLI, @angular/build, compiler-cli (build only) | 22.2.5 / 22.2.5 / 22.2.4 | `frontend/package-lock.json` | same window as Angular 22 | supported |
| TypeScript (build only) | 6.0.3 | `frontend/package-lock.json` | TypeScript has no long-term support policy; the version supported by Angular 22 is what matters and the build passes with it | not verified offline |
| Caddy reverse proxy (decision D76) | 2.10.2 (image caddy:2.10.2-alpine) | `docker/web.Dockerfile` (CADDY_IMAGE) | Caddy 2.x is the maintained line; no fixed support window is published; newer 2.x patch releases may exist (chosen offline) | not verified offline (integrator: confirm the tag, prefer the newest 2.x patch, record the digest) |
| .NET runtime image | mcr.microsoft.com/dotnet/aspnet:10.0.14-noble | `docker/api.Dockerfile`, `docker/worker.Dockerfile` (DOTNET_RUNTIME_IMAGE) | as .NET 10 (to about November 2028); Ubuntu 24.04 LTS standard support to 2029 | supported (tag not verified against the registry) |
| .NET SDK image (build only) | mcr.microsoft.com/dotnet/sdk:10.0.403-noble | same files (DOTNET_SDK_IMAGE) | matches `backend/global.json` 10.0.403 | supported (tag not verified against the registry) |
| Node image (build only) | node:24.15.0-bookworm-slim | `docker/web.Dockerfile` (NODE_IMAGE) | Node 24 LTS to April 2028; Debian 12 | supported (tag not verified against the registry) |
| PostgreSQL image | postgres:18.6 | `deploy/compose.yaml` (WW_POSTGRES_IMAGE, env file) | PostgreSQL 18 to about November 2030; run the latest minor (stack rules: 18.6 or later) | supported (the run container is 18.6; tag postgres:18.6 itself not present on the build host) |

## Backend packages

| Package | Version | Support / currency note | Status |
|---|---|---|---|
| Microsoft.AspNetCore.Authentication.OpenIdConnect | 10.0.14 | part of ASP.NET Core 10 servicing | supported |
| Microsoft.AspNetCore.OpenApi (Run 6 R4a PLT-29; adopted 2026-11-09) | 10.0.14 | part of ASP.NET Core 10 servicing (same version line as the runtime, to about November 2028) | supported |
| Microsoft.OpenApi (dependency of Microsoft.AspNetCore.OpenApi) | 2.12.2 | the 2.x line required by ASP.NET Core 10 OpenApi; no fixed support window is published | supported as current line; end date not verified offline |
| QRCoder | 1.8.1 | community library, MIT; maintained on GitHub; no fixed support policy | not verified offline |
| MailKit (with MimeKit 4.18.2, BouncyCastle.Cryptography 2.7.0) | 4.18.2 | community library, MIT; actively released; no fixed support policy | not verified offline |
| ITfoxtec.Identity.Saml2 (with Microsoft.IdentityModel.Tokens.Saml 8.22.0; System.Security.Cryptography.Xml pinned 10.0.13) | 4.21.0 | community library maintained by FoxIDs, BSD-3-Clause; actively released (4.21.0 of 2026-09-15); checked 2026-11-02 from the installed package; no fixed support policy | not verified offline |
| Fido2 (with Fido2.Models 4.3.2, NSec.Cryptography 25.4.0, libsodium 1.0.20.1) | 4.3.2 | community library, MIT; latest stable 4.x (a 5.0 preview exists and is not used, decision D3); checked 2026-11-02 from the installed package; no fixed support policy | not verified offline |
| System.Security.Cryptography.Pkcs (MimeKit dependency) | 10.0.13 | part of .NET 10 | supported |
| Microsoft.IdentityModel.* (OIDC and SAML dependencies) | 8.19.2 (Protocols, Protocols.OpenIdConnect, JsonWebTokens, System.IdentityModel.Tokens.Jwt); 8.22.0 (Tokens, Tokens.Saml, Xml, Logging, Abstractions) | Microsoft identity libraries, no fixed LTS window; two minor versions resolve side by side since Run 2 (restore graph checked 2026-11-02) | not verified offline |
| Microsoft.Bcl.Cryptography (Microsoft.IdentityModel.Tokens dependency) | 10.0.2 | part of the .NET 10 servicing family | supported |
| System.Security.Cryptography.Xml (central pin) | 10.0.13 | part of .NET 10; pinned above 10.0.12 (three High advisories). Shipped projects take the assembly from the 10.0.14 shared framework | supported |
| xunit.v3, xunit.runner.visualstudio (tests only) | 4.0.2, 4.0.1 | test-only, not shipped | not verified offline (no runtime exposure) |
| Microsoft.NET.Test.Sdk (tests only) | 18.11.0 | test-only, not shipped | not verified offline (no runtime exposure) |
| Microsoft.AspNetCore.Mvc.Testing (tests only) | 10.0.14 | part of ASP.NET Core 10 | supported |
| Microsoft.CodeAnalysis.CSharp (structural tests only) | 5.9.0 | test-only, not shipped | not verified offline (no runtime exposure) |

## Frontend packages

| Package | Version | Support / currency note | Status |
|---|---|---|---|
| rxjs | 7.8.2 | 7.x is the line Angular 22 supports; no fixed support policy | not verified offline |
| tslib | 2.9.1 | TypeScript runtime helpers, no support policy | not verified offline |
| jsqr | 1.4.0 | fallback QR decoder used only when the browser has no BarcodeDetector (decision D69). 1.4.0 is the newest version known; the project has had no release for several years, so treat it as **unmaintained**. Exposure is limited: it decodes camera frames in the user's browser and makes no network call | not verified offline; flagged for the Orchestrator as an unmaintained dependency |
| @playwright/test (E2E only) | 1.64.1 | test-only | not verified offline (no runtime exposure) |
| vitest, jsdom, prettier (dev only) | 5.0.5, 30.1.3, 3.9.10 | dev-only | not verified offline (no runtime exposure) |

## Findings of this check

- No component in use is past its end of life on 2026-10-31, as far as can be determined offline.
- Nearest end of support among shipped components: Angular 22 active support ends 2027-06 (LTS to 2028-06). Plan the move to the next Angular major before 2028-06.
- jsqr 1.4.0 is unmaintained (no recent release). It has no known vulnerability in `npm audit --omit=dev` as of the R5b scan (0 vulnerabilities, 2026-10-31). Follow-on: watch it, or replace it if browsers without BarcodeDetector stop being a target.
- Rows marked "not verified offline" need a connected check at release (PLT-25 AC3); the release report lists the result.
- Vulnerability status is not part of this file: see the scan results in `docs/licence-register.md` and the release report (`dotnet list backend\Wrenchwell.sln package --vulnerable --include-transitive`; `npm audit --omit=dev` in `frontend/`).

## Run 2 re-check (2026-11-02, Round E)

Versions re-read from `backend/Directory.Packages.props`, `frontend/package.json` and `frontend/package-lock.json`: no
row above differs from disk. Round E (custody) added no package. Support dates were not re-checked online; the rows
marked "not verified offline" stay as they are.

## Run 3 re-check (2026-11-04, at `344590d`, R6 close)

Versions re-read from `backend/Directory.Packages.props`, `frontend/package.json` and `frontend/package-lock.json`: none of
them changed since the Run 3 delivery commit `4f2b69d` (`git diff 4f2b69d` on those files and on every `.csproj` shows
project references only). Run 3 up to R6 added no package, so no row above changes. Support dates were not re-checked
online; rows marked "not verified offline" stay as they are.

Owed at R7 close: R7a adds a small browser QR encoder (fork F127; name and version TBD in
[licence-register.md](licence-register.md)). Add a row to "Frontend packages" with its version and maintenance status,
and note whether it is maintained (the jsqr finding above shows why this matters for small single-purpose packages).

## Run 4 re-check (2026-11-06, at `5c42baf`, R7 close; round R8 docs, CO-6 AC6)

Versions re-read from `backend/Directory.Packages.props`, `frontend/package.json` and `frontend/package-lock.json`: none of
them changed since the Run 4 cut `27dd14b` (`git diff 27dd14b HEAD` on those files and on every `.csproj` shows project
references and shared-framework references only). Run 4 added no package (Addendum D27), so no version row above changes.
Support dates were not re-checked online; rows marked "not verified offline" stay as they are.

New use of an existing package, recorded for currency:

| Package | Version | Support / currency note | Status |
|---|---|---|---|
| @angular/cdk, entry point `@angular/cdk/drag-drop` (schedule board, R6a, lazy chunk only) | 22.2.5 | part of Angular CDK; same support window as Angular 22 (row "Angular Material, CDK" above: active to 2027-06, LTS to 2028-06). Upgrade together with Angular and Material | supported |
| uqr (carried from Run 3, R7a, F127; the row owed at Run 3 R7 close) | 0.1.3 | small single-purpose QR encoder (unjs), MIT, no dependencies; lazy chunk on the work order detail and print view, no network call. Release cadence not verified offline | not verified offline; watch like jsqr |

Findings: no new finding. The Angular 22 LTS end (2028-06) stays the nearest end of support among shipped components and
now also covers the board's drag and drop.

## Run 5 re-check (2026-11-08)

**No package was added or changed in Run 5** (parts, inventory and purchasing). Checked by reading
`backend/Directory.Packages.props` and `frontend/package.json` on this date: every package they list already has a row in
`docs/licence-register.md`, and the Run 5 modules add no package reference of their own. No version is restated here, so
the versions and support statuses in the tables above stand as they were. Support dates were not re-fetched (offline
check, as before); the lifecycle status of each row above is **not re-verified** by this step. The release step re-runs
the currency check and the vulnerability scans.

## Run 8 currency check (2026-11-11, MR8-01 / D40 / fork F1 not taken)

Expo SDK 58 and React Native 0.88 ARE the current stable lineage on the public registry at the 1b start: expo
`latest` = 58.0.24, react-native `latest` = 0.88.1 (0.89 is rc). Every planned expo-* companion publishes a 58.x
version (see the Run 8 licence-register section for the exact pins). /mobile pins EXACT versions (no ^ or ~, R8-01)
with `save-exact` set at the project. TypeScript is pinned 5.9.3 (not the template's 6.0.3) for the openapi-typescript
7.13.0 peer range; revisit when openapi-typescript supports TS 6. `npm audit --omit=dev`: 0 critical / 0 high /
20 moderate / 1 low at scaffold (R8-02: recorded, re-run per round, never stops the run). Node v24.15.0 confirmed live
on the build machine (matches stack rules).
