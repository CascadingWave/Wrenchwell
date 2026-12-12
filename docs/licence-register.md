# Wrenchwell licence register

No-spend rule: no paid library, service or cloud account. Every package is checked at adoption from the installed
package metadata (NuGet `.nuspec` licence expression, npm `package.json` licence field) and recorded here before it is
merged. Technical Architecture section 24 lists the planned set; items it tagged [U] are resolved below when adopted.

| Package | Version | Use | Licence (as read from the installed package) | Checked | Ships |
|---|---|---|---|---|---|
| .NET 10 runtime, ASP.NET Core (incl. Data Protection, Identity core password hasher), EF Core | 10.0.14 | backend framework | MIT | 2026-10-30 | yes |
| Npgsql | 10.0.3 | PostgreSQL driver | PostgreSQL | 2026-10-30 | yes |
| Npgsql.EntityFrameworkCore.PostgreSQL | 10.0.3 | EF Core provider (TA 24 [U], resolved) | PostgreSQL | 2026-10-30 | yes |
| QRCoder | 1.8.1 | QR codes (MFA setup; asset labels and operator badges from R5b) | MIT | 2026-10-30 | yes |
| Microsoft.AspNetCore.Authentication.OpenIdConnect (+ transitive Microsoft.IdentityModel.Protocols, .Protocols.OpenIdConnect, .JsonWebTokens, System.IdentityModel.Tokens.Jwt 8.19.2; Microsoft.IdentityModel.Tokens resolves to 8.22.0 since Run 2, lifted by the SAML packages) | 10.0.14 | OpenID Connect sign-in (PLT-14, R3): OpenIdConnectMessage, JsonWebKeySet, JsonWebTokenHandler behind IExternalLoginProvider | MIT (nuspec licence expression, all four packages) | 2026-10-30 | yes |
| MailKit | 4.18.2 | SMTP client for mail through the licensee's own server (PLT-27, PLT-28; round R3) | MIT (nuspec licence expression) | 2026-10-30 | yes |
| MimeKit (MailKit dependency) | 4.18.2 | MIME message building | MIT (nuspec licence expression) | 2026-10-30 | yes |
| BouncyCastle.Cryptography (MimeKit dependency) | 2.7.0 | cryptography used by MimeKit | MIT (nuspec licence expression) | 2026-10-30 | yes |
| ITfoxtec.Identity.Saml2 | 4.21.0 | SAML 2.0 service provider (SP-initiated sign-in, signed assertions; C-01, decision D1); metadata is pasted, never fetched; no outbound call | BSD-3-Clause (nuspec licence expression; repository ITfoxtec/ITfoxtec.Identity.Saml2, commit aeb3c67; README promotes FoxIDs, no licence condition) | 2026-11-02 | yes |
| Microsoft.IdentityModel.Tokens.Saml (ITfoxtec dependency) | 8.22.0 | SAML token types | MIT (nuspec licence expression) | 2026-11-02 | yes |
| Microsoft.IdentityModel.Xml, .Tokens, .Logging, .Abstractions (Tokens.Saml dependencies) | 8.22.0 | XML signature and token support | MIT (nuspec licence expression, all four; checked 2026-11-02 in the local NuGet cache) | 2026-11-02 | yes |
| Microsoft.Bcl.Cryptography (Microsoft.IdentityModel.Tokens 8.22.0 dependency) | 10.0.2 | cryptography helpers | MIT (nuspec licence expression; checked 2026-11-02 in the local NuGet cache) | 2026-11-02 | yes |
| System.ServiceModel.Primitives (ITfoxtec dependency) | 10.0.652802 | XML security primitives | MIT (nuspec licence expression) | 2026-11-02 | yes |
| System.Security.Cryptography.Xml (ITfoxtec dependency, pinned) | 10.0.13 | XML signature validation; pinned above the transitive 10.0.12 (three high DoS advisories fixed in 10.0.13). The shipped projects get the assembly from the ASP.NET Core 10.0.14 shared framework (the restore prunes the package there); the test projects restore 10.0.13 (docs/security/vulnerability-management.md) | MIT | 2026-11-02 | yes (as part of the shared framework) |
| Fido2 (fido2-net-lib) | 4.3.2 | passkeys as a second factor (WebAuthn registration and assertion; C-02, decision D3); no metadata service configured, so it makes no outbound call | MIT (nuspec licence expression; repository passwordless-lib/fido2-net-lib, commit f7ed63c) | 2026-11-02 | yes |
| Fido2.Models (Fido2 dependency) | 4.3.2 | WebAuthn data types | MIT (nuspec licence expression) | 2026-11-02 | yes |
| NSec.Cryptography (Fido2 dependency) | 25.4.0 | EdDSA signature verification | MIT (nuspec licence expression) | 2026-11-02 | yes |
| libsodium (NSec dependency, native) | 1.0.20.1 | native crypto library used by NSec | ISC (nuspec licence expression) | 2026-11-02 | yes |
| System.Formats.Cbor, Microsoft.Bcl.Memory, Microsoft.Extensions.Http (Fido2 dependencies) | declared 9.0.0, 9.0.14, 9.0.0; System.Formats.Cbor centrally pinned to 10.0.16 (Run 7 pin 10.0.15, GHSA-vmv3-wvjp-wqpj / CVE-2026-118747, 2026-11-11; raised in Run 20 for GHSA-jhxf-6qff-p2jg; Microsoft.Bcl.Cryptography also pinned to 10.0.16) | CBOR decoding, memory helpers, HTTP client factory (registered, unused). Only Microsoft.Bcl.Memory 9.0.14 is restored as a package; System.Formats.Cbor and Microsoft.Extensions.Http are pruned and come from the .NET 10.0.14 shared framework (`obj/project.assets.json`, checked 2026-11-02) | MIT | 2026-11-02 | yes |
| System.Security.Cryptography.Pkcs (MimeKit dependency) | 10.0.13 | .NET PKCS support | MIT (nuspec licence expression) | 2026-10-30 | yes |
| xunit.v3, xunit.runner.visualstudio | 4.0.2, 4.0.1 | backend tests | Apache-2.0 | 2026-10-30 | no |
| Microsoft.AspNetCore.OpenApi (Run 6 R4a PLT-29, K325) | 10.0.14 | OpenAPI 3 document of /api/v1 generated from the minimal API metadata (GET /api/v1/openapi.json, docs/api/openapi.v1.json); build-time and in-process only, no network call | MIT (nuspec licence expression, read 2026-11-09 from the restored package) | 2026-11-09 | yes |
| Microsoft.OpenApi (Microsoft.AspNetCore.OpenApi dependency, range [2.12.2, 3.0.0)) | 2.12.2 | OpenAPI object model and JSON writer | MIT (nuspec licence expression, read 2026-11-09 from the local NuGet cache) | 2026-11-09 | yes |
| Microsoft.NET.Test.Sdk, Microsoft.AspNetCore.Mvc.Testing, Microsoft.CodeAnalysis.CSharp | 18.11.0, 10.0.14, 5.9.0 | tests, structural checks | MIT | 2026-10-30 | no |
| Angular (core, common, router, forms, platform-browser, compiler), Angular CLI and build | 22.2.x | frontend framework | MIT | 2026-10-30 | yes |
| Angular Material, CDK | 22.2.5 | the one control library | MIT | 2026-10-30 | yes |
| RxJS | 7.8.2 | frontend | Apache-2.0 | 2026-10-30 | yes |
| tslib | 2.9.1 | frontend runtime helpers | 0BSD | 2026-10-30 | yes |
| TypeScript | 6.0.3 | build | Apache-2.0 | 2026-10-30 | no |
| Vitest, jsdom | 5.0.5, 30.1.3 | frontend unit tests (Angular CLI default runner) | MIT | 2026-10-30 | no |
| @playwright/test (+ Chromium headless shell downloaded by Playwright) | 1.64.1 | E2E | Apache-2.0 | 2026-10-30 | no |
| jsqr | 1.4.0 | QR decoding in the phone-browser scan screens when the browser has no BarcodeDetector (R5b, AST-24, PLT-53); bundled in the app as a lazy chunk, never loaded from a CDN | Apache-2.0 (package.json licence field) | 2026-10-31 | yes |
| uqr | 0.1.3 | QR encoding of the work order link on the detail and print view (R7a, F127); bundled as a lazy chunk, never loaded from a CDN | MIT (package.json licence field) | 2026-11-04 | yes |

UX1 (2026-11-01): the line-icon set of UI Standard v2 rule 9.13 (`frontend/src/app/shell/icons.ts`) is **own work**: stroke
icons on a 24px grid drawn for the approved Wrenchwell usability samples and `design/ui-spec/assets/shell.js`, shipped inline
as an SVG sprite. No third-party icon set, font or CDN is used; nothing to license.

Not adopted (decisions D08, D23): Otp.NET (TOTP is own code on System.Security.Cryptography, RFC 6238 vectors tested);
an icon font (Material icon font was [U]; screens use text and HTML entities, as the mockups do). Not adopted per TA 24:
QuestPDF, FluentAssertions 8+, MediatR, AutoMapper, MassTransit, Keycloak, any CDN asset.

Vulnerability scans at adoption (2026-10-30): `dotnet list backend\Wrenchwell.sln package --vulnerable --include-transitive`
reported no vulnerable packages in any project; `npm audit --omit=dev` in frontend/ found 0 vulnerabilities. Re-run after adopting the OpenID Connect package (R3, 2026-10-30): no vulnerable packages; npm audit 0 vulnerabilities.

Angular 22 support window (confirmed against angular.dev/reference/releases on 2026-10-30): ^22.0.0 Active, released
2026-06-03, active support ends 2027-06, LTS ends 2028-06.

R5b (2026-10-31): jsqr 1.4.0 adopted (no dependencies). `npm audit --omit=dev` in frontend/: 0 vulnerabilities. Code 128 barcodes are the product's own encoder (no package). `dotnet list backend\Wrenchwell.sln package --vulnerable --include-transitive`: no vulnerable packages in any project (Labels projects included).

## Complete dependency inventory (PLT-25 AC4, PLT-07 dependency list) - checked 2026-10-31 (R6b), Run 2 rows added 2026-11-02

Every direct backend package (from the `PackageReference` items of every `.csproj`, versions from
`backend/Directory.Packages.props`) and every frontend production dependency (`frontend/package.json` `dependencies`,
installed versions from `frontend/package-lock.json`). Licences were read offline: NuGet licence expressions from the
`.nuspec` files in the local NuGet cache, npm licences from the `license` field recorded in `package-lock.json`. No
network call was made for this check. Transitive packages already recorded in the table above (MimeKit,
BouncyCastle.Cryptography, System.Security.Cryptography.Pkcs, Microsoft.IdentityModel.*) are not repeated. The release
step (PLT-25 AC1) regenerates the full transitive list from the scan of the same build; this table is the reviewed
baseline it is compared with.

### Backend (NuGet; source nuget.org)

| Package | Version | Used by (project) | Licence (nuspec expression) | Source / project URL | Ships |
|---|---|---|---|---|---|
| Microsoft.AspNetCore.App (shared framework) | 10.0.14 runtime | Api, Hosting, modules (FrameworkReference, 10 projects) | MIT | https://github.com/dotnet/aspnetcore | yes |
| Microsoft.EntityFrameworkCore | 10.0.14 | Wrenchwell.Data | MIT | https://docs.microsoft.com/ef/core/ | yes |
| Microsoft.EntityFrameworkCore.Relational | 10.0.14 | Wrenchwell.Data | MIT | https://docs.microsoft.com/ef/core/ | yes |
| Npgsql | 10.0.3 | Wrenchwell.Data | PostgreSQL | https://github.com/npgsql/npgsql | yes |
| Npgsql.EntityFrameworkCore.PostgreSQL | 10.0.3 | Wrenchwell.Data | PostgreSQL | https://github.com/npgsql/efcore.pg | yes |
| Microsoft.AspNetCore.Authentication.OpenIdConnect | 10.0.14 | Wrenchwell.Modules.Identity | MIT | https://asp.net/ | yes |
| Microsoft.AspNetCore.OpenApi (+ transitive Microsoft.OpenApi 2.12.2, MIT) | 10.0.14 | Wrenchwell.Api (Run 6 R4a PLT-29) | MIT | https://asp.net/ | yes |
| QRCoder | 1.8.1 | Wrenchwell.Modules.Identity, Wrenchwell.Modules.Labels | MIT | nuget.org/packages/QRCoder (no project URL in nuspec) | yes |
| MailKit | 4.18.2 | Wrenchwell.Modules.Notifications | MIT | http://www.mimekit.net/ | yes |
| Fido2 | 4.3.2 | Wrenchwell.Modules.Identity (Run 2 C-02) | MIT | github.com/passwordless-lib/fido2-net-lib (nuspec project URL) | yes |
| ITfoxtec.Identity.Saml2 | 4.21.0 | Wrenchwell.Modules.Identity (Run 2 C-01) | BSD-3-Clause | www.foxids.com/components/identitysaml2 (nuspec project URL) | yes |
| System.Security.Cryptography.Xml (central transitive pin, no PackageReference) | 10.0.13 | pinned in `backend/Directory.Packages.props` for the ITfoxtec dependency (Run 2 C-01) | MIT | nuget.org/packages/System.Security.Cryptography.Xml | yes (shared framework) |
| Microsoft.NET.Test.Sdk | 18.11.0 | Tests.Unit, Tests.Integration, Tests.Structural | MIT | https://github.com/microsoft/vstest | no |
| xunit.v3 | 4.0.2 | Tests.Unit, Tests.Integration, Tests.Structural | Apache-2.0 | nuget.org/packages/xunit.v3 | no |
| xunit.runner.visualstudio | 4.0.1 | Tests.Unit, Tests.Integration, Tests.Structural | Apache-2.0 | nuget.org/packages/xunit.runner.visualstudio | no |
| Microsoft.AspNetCore.Mvc.Testing | 10.0.14 | Tests.Integration, Tests.Structural | MIT | https://asp.net/ | no |
| Microsoft.CodeAnalysis.CSharp | 5.9.0 | Tests.Structural | MIT | https://github.com/dotnet/roslyn | no |
| Azure.Storage.Blobs (+ Azure.Storage.Common 12.29.1, Azure.Core 1.60.0, System.ClientModel 1.14.0, System.Memory.Data 10.0.9, System.IO.Hashing 11.0.0, Microsoft.Bcl.AsyncInterfaces 10.0.9: MIT) | 12.30.2 | Wrenchwell.Modules.Files (Run 18 R2, E1b; used only when Storage:Provider is AzureBlob) | MIT | https://github.com/Azure/azure-sdk-for-net | yes |
| Azure.Identity (+ Microsoft.Identity.Client 4.84.2, Microsoft.Identity.Client.Extensions.Msal 4.84.2, Microsoft.IdentityModel.Abstractions 8.14.0, System.Security.Cryptography.ProtectedData 4.5.0: MIT) | 1.21.0 | Wrenchwell.Modules.Files (Run 18 R2; managed identity for Azure Blob) | MIT | https://github.com/Azure/azure-sdk-for-net | yes |
| AWSSDK.S3 (+ AWSSDK.Core 4.1.1.3, AWSSDK.Extensions.Numerics 4.1.0: Apache-2.0; Apache.Arrow 22.1.0: Apache-2.0, licence file in the package) | 4.1.4 | Wrenchwell.Modules.Files (Run 18 R2, E1b; used only when Storage:Provider is S3) | Apache-2.0 | https://github.com/aws/aws-sdk-net | yes |

### Frontend production dependencies (npm; source registry.npmjs.org)

| Package | Declared | Installed (lock) | Licence (lock `license`) | Source | Ships |
|---|---|---|---|---|---|
| @angular/cdk | ^22.2.5 | 22.2.5 | MIT | https://registry.npmjs.org/@angular/cdk | yes |
| @angular/common | ^22.2.0 | 22.2.4 | MIT | https://registry.npmjs.org/@angular/common | yes |
| @angular/compiler | ^22.2.0 | 22.2.4 | MIT | https://registry.npmjs.org/@angular/compiler | yes |
| @angular/core | ^22.2.0 | 22.2.4 | MIT | https://registry.npmjs.org/@angular/core | yes |
| @angular/forms | ^22.2.0 | 22.2.4 | MIT | https://registry.npmjs.org/@angular/forms | yes |
| @angular/material | ^22.2.5 | 22.2.5 | MIT | https://registry.npmjs.org/@angular/material | yes |
| @angular/platform-browser | ^22.2.0 | 22.2.4 | MIT | https://registry.npmjs.org/@angular/platform-browser | yes |
| @angular/router | ^22.2.0 | 22.2.4 | MIT | https://registry.npmjs.org/@angular/router | yes |
| jsqr | 1.4.0 | 1.4.0 | Apache-2.0 | https://registry.npmjs.org/jsqr | yes |
| uqr | 0.1.3 | 0.1.3 | MIT | https://registry.npmjs.org/uqr | yes |
| rxjs | ~7.8.0 | 7.8.2 | Apache-2.0 | https://registry.npmjs.org/rxjs | yes |
| tslib | ^2.3.0 | 2.9.1 | 0BSD | https://registry.npmjs.org/tslib | yes |

Frontend build and test tools (not shipped): @angular/build 22.2.5, @angular/cli 22.2.5, @angular/compiler-cli 22.2.4
(MIT); @playwright/test 1.64.1 (Apache-2.0); jsdom 30.1.3 (MIT); prettier 3.9.10 (MIT); typescript 6.0.3 (Apache-2.0);
vitest 5.0.5 (MIT).

Runtime components that are not packages: Node.js (runs `scripts/serve-static.mjs` in development, Node built-ins only;
MIT); PostgreSQL 18 server (PostgreSQL licence); the reverse proxy Caddy (decision D76, Apache-2.0). The container
images of the installed edition are below.

### Container images (packaging, R6a, 2026-10-31)

Pinned by tag in `docker/*.Dockerfile` (build arguments) and `deploy/compose.yaml`. Licences are those of the main
component as published by its project; each image also carries an operating-system layer whose packages keep their
own licences (see the note below). Tags were chosen offline and are **not verified against the registries**: the
integrator confirms each tag exists when building, records the image digest in the release notes, and runs the scans
of PLT-25 on the built images.

| Image (tag) | Used for | Main component licence | Operating-system layer | Ships to licensees |
|---|---|---|---|---|
| mcr.microsoft.com/dotnet/sdk:10.0.403-noble | build stage of the api, worker and tools images (dotnet publish) | MIT (.NET SDK) | Ubuntu 24.04 | no (build only) |
| mcr.microsoft.com/dotnet/aspnet:10.0.16-noble | runtime of wrenchwell/api (with Wrenchwell.Tools) and wrenchwell/worker | MIT (.NET and ASP.NET Core runtime 10.0.16; 10.0.14 is affected by GHSA-jhxf-6qff-p2jg) | Ubuntu 24.04 | yes (image layers) |
| node:24.15.0-bookworm-slim | build stage of wrenchwell/web (npm ci, ng build) | MIT (Node.js) | Debian 12 | no (build only) |
| caddy:2.10.2-alpine | runtime of wrenchwell/web (reverse proxy, TLS, static files) | Apache-2.0 (Caddy) | Alpine Linux 3 | yes (image layers) |
| postgres:18.6 | database service of the compose set | PostgreSQL licence | Debian | yes (in the release tarball) |

Note for counsel and the Orchestrator (not legal advice): the operating-system layers include packages under copyleft
licences (for example GNU bash and coreutils in the Ubuntu and Debian layers, BusyBox in Alpine). Distributing the
images to licensees is distributing those packages; the usual practice is to keep the base images unmodified, name
them (this table), and make the corresponding source available or point to the distribution's source archives. The
release step should confirm the approach (A13, A16).

All licences above are permissive (MIT, Apache-2.0, PostgreSQL, 0BSD). None requires source disclosure of Wrenchwell;
Apache-2.0 packages require their NOTICE files to travel with redistribution where present. This is a register, not
legal advice; commercial redistribution terms are for counsel (A13, A16).

Run 2 final check (2026-11-02, Round E): every `PackageVersion` in `backend/Directory.Packages.props` and every
dependency and devDependency in `frontend/package.json` (installed versions from `frontend/package-lock.json`) has a row
with the version in use. Round E (custody) added no package. Project URLs added in Run 2 rows are written without a
scheme because this file is embedded in the About screen and scanned by `scripts/ops/egress-scan`.

### Run 3 (2026-11-04, checked at `344590d`, R6 close)

Method: `git diff 4f2b69d -- frontend/package.json frontend/package-lock.json backend/Directory.Packages.props
'*.csproj'` (4f2b69d is the Run 3 delivery commit). Result: **no third-party package was added or changed in Run 3 up to
R6.** `frontend/package.json`, `frontend/package-lock.json` and `backend/Directory.Packages.props` are unchanged. The
`.csproj` changes are project references only: the new projects `Wrenchwell.Modules.Work` and
`Wrenchwell.Modules.Work.Contracts` (referenced by Api, Hosting and Tests.Unit) and a `FrameworkReference` to
`Microsoft.AspNetCore.App` in `Wrenchwell.Modules.Work` (Data Protection for the intake form token, F22; already
recorded above as the shared framework). Run 3 features that could have needed a library use existing code instead:
the intake link QR uses the existing QRCoder 1.8.1 through the Labels `ICodeRenderer` (SVG); photo type checks and
metadata stripping are the product's own byte-level code (`ImageSanitizer`, no image library); print is an HTML view with
the browser's print-to-PDF (no PDF library, decision D58); CSV neutralisation is the product's own code.

| Package | Version | Use | Licence (as read from the installed package) | Checked | Ships |
|---|---|---|---|---|---|
| uqr (unjs) | 0.1.3 | QR image of a work order's `/w/:code` link drawn in the browser on the detail and the print view (R7a, fork F127); lazy chunk; no network call; no dependencies | MIT (package.json licence field) | 2026-11-04 | yes (lazy chunk) |

At R7 close: fill the row above from `frontend/package-lock.json`, add it to the frontend production dependency table,
run `npm audit --omit=dev` in `frontend/` and record the result here, and re-run the `git diff` above for any other R7a
package. If R7a uses own code instead of a package, replace the row with that statement.

### Run 4 (2026-11-06, checked at `5c42baf`, R7 close; round R8 docs, CO-6 AC6)

Method: `git diff 27dd14b HEAD -- frontend/package.json frontend/package-lock.json backend/Directory.Packages.props
'*.csproj'` (27dd14b is the trunk at the Run 4 cut). Result: **no third-party package was added or changed in Run 4
(Addendum D27: no new library licence).** `frontend/package.json`, `frontend/package-lock.json` and
`backend/Directory.Packages.props` are unchanged. The `.csproj` changes are project references only: the new projects
`Wrenchwell.Modules.Scheduling`, `Wrenchwell.Modules.Scheduling.Contracts`, `Wrenchwell.Modules.Automation` and
`Wrenchwell.Modules.Automation.Contracts` (no `PackageReference`; Scheduling and Automation carry a `FrameworkReference`
to `Microsoft.AspNetCore.App`, already recorded above as the shared framework), plus project references from Work,
Work.Contracts and Tests.Unit.

One existing package gained a new use; it is recorded explicitly here (fork F18, open question Q5):

| Package | Version | Use | Licence (as read from the installed package) | Checked | Ships |
|---|---|---|---|---|---|
| @angular/cdk (drag-drop entry point `@angular/cdk/drag-drop`) | 22.2.5 (declared ^22.2.5, `frontend/package-lock.json`) | Run 4 R6a: drag and drop of cards on the schedule board (PLN-01, Addendum D15 "CDK drag-drop only if already installed"). Imported only by `frontend/src/app/features/scheduling/pln-board.ts` inside the lazy board chunk; every drag also has the keyboard "Schedule to..." dialog. No network call | MIT (package-lock `license` field; already a declared dependency as Angular Material's peer, row "Angular Material, CDK" above) | 2026-11-06 | yes (lazy chunk) |
| parse5 (CDK dependency, unchanged since Run 1) | 8.0.1 | HTML parser used by CDK tooling; not imported by Wrenchwell code | MIT (package-lock `license` field) | 2026-11-06 | as part of CDK |

Run 4 features that could have needed a library use existing code instead: PM schedule calendars, business days, time
zones and deadline clocks are the product's own code (`SiteDateMath` in Tenancy.Contracts, `ClockTemplateService` /
`DeadlineClocks` in Modules.Work; no scheduler library such as Quartz, Hangfire, Cronos or NCrontab: re-grounding search
at Gate 3); the background sweeps run in the existing Worker job loop (`OrganizationJobs`); the schedule board is one
standalone CSS-grid component (no calendar, Gantt or kanban library); the automation engine is own code (no rules or
scripting library); PM CSV import and export reuse the product's CSV writer and formula neutralisation (`CsvText`).

Vulnerability scans: not re-run by the R8 documentation step (the build gate owns the scans; the dependency set is
unchanged since the Run 3 scans recorded above). The release step re-runs `dotnet list backend\Wrenchwell.sln package
--vulnerable --include-transitive` and `npm audit --omit=dev` in `frontend/` on the Run 4 build and records the result.

**2026-11-08, Run 5 (parts, inventory and purchasing): no package was added.** The Run 5 projects (`Wrenchwell.Modules.Inventory`,
`Wrenchwell.Modules.Purchasing` and their Contracts projects) and the frontend `parts` and `purchasing` features use only
packages already in this register. Labels reuse QRCoder and the existing Code 128 renderer behind `ICodeRenderer`; the
purchase order print view is HTML for the browser (no PDF library); there is no email or fax library for purchasing (mail
goes through the existing MailKit outbox); CSV uses the product's own `CsvText`; scheduling of the reorder sweep reuses the
existing Worker job loop. Every package named in `backend/Directory.Packages.props` and `frontend/package.json` was read
on this date and each has a row above. This register is otherwise unchanged by Run 5. The vulnerability scans are the build
gate's and are not re-run by this documentation step.

## Run 8 (native mobile, /mobile independent npm project; licences read from each installed package.json, 2026-11-11)

| Package | Version | Use | Licence (as read from the installed package) | Checked | Ships |
|---|---|---|---|---|---|
| expo (+ expo-constants 58.0.16, expo-linking 58.0.17, expo-splash-screen 58.0.14, expo-status-bar 58.0.5, expo-symbols 58.0.5, expo-system-ui 58.0.7, expo-web-browser 58.0.8, expo-font 58.0.12, expo-device 58.0.5, expo-image 58.0.18, expo-glass-effect 58.0.5, @expo/ui 58.0.28) | 58.0.24 | the managed Expo runtime and the template's router peer set | MIT (every listed package) | 2026-11-11 | yes (app) |
| expo-router | 58.0.31 | navigation (D20: custom-scheme deep links only) | MIT | 2026-11-11 | yes (app) |
| expo-sqlite | 58.0.16 | encrypted local store, SQLCipher config (D6) | MIT | 2026-11-11 | yes (app) |
| expo-secure-store | 58.0.3 | store key, refresh token, device secret in the platform keystore (D5) | MIT | 2026-11-11 | yes (app) |
| expo-local-authentication | 58.0.3 | biometric gate over the PIN (MOB-19) | MIT | 2026-11-11 | yes (app) |
| expo-camera | 58.0.14 | photos and barcode scan (MOB-11, MOB-12) | MIT | 2026-11-11 | yes (app) |
| expo-image-manipulator | 58.0.16 | photo compression and markup export (MOB-11) | MIT | 2026-11-11 | yes (app) |
| expo-network | 58.0.5 | connectivity triggers for the sync loop (MR8-16) | MIT | 2026-11-11 | yes (app) |
| expo-task-manager / expo-background-task | 58.0.14 / 58.0.13 | opportunistic background sync (SQ-7: correctness never depends on it) | MIT | 2026-11-11 | yes (app) |
| expo-notifications | 58.1.9 | push token and local routing (MOB-14; live delivery is a disabled seam, D16) | MIT | 2026-11-11 | yes (app) |
| react / react-dom / react-native / react-native-web | 19.3.0 / 19.3.0 / 0.88.1 / 0.21.4 | UI runtime and the Chromium test target (D30) | MIT | 2026-11-11 | yes (app) |
| react-native-screens / safe-area-context / gesture-handler / reanimated / worklets | 4.30.1 / 5.11.1 / 3.3.0 / 4.7.1 / 0.13.0 | expo-router peer set | MIT | 2026-11-11 | yes (app) |
| @noble/ciphers | 2.4.0 | per-file AES-GCM for photos and documents (D7; audited, pure TS) | MIT | 2026-11-11 | yes (app) |
| @noble/curves | 2.4.0 | the signature over a grant (src/auth/grantSignature.ts; pure TS, same author as @noble/ciphers); registered late in Run 17 R4 (S17-21): the package was already in the app, its LICENSE (MIT, Paul Miller) read 2026-12-07 | MIT | 2026-12-07 | yes (app) |
| react-native-view-shot | 6.1.1 | flattens a photo markup to an image (src/media/flatten.native.ts, camera markup); registered late in Run 17 R4 (S17-21): already in the app, its LICENSE (MIT, Gaetan Renaudeau) read 2026-12-07 | MIT | 2026-12-07 | yes (app) |
| typescript | 5.9.3 | compiler (dev; 5.x for the openapi-typescript peer) | Apache-2.0 | 2026-11-11 | no (dev) |
| jest / jest-expo / @testing-library/react-native / @types/jest / @types/react | 30.5.2 / 58.0.14 / 14.1.0 / 30.0.0 / 19.3.0 | unit tests (dev) | MIT | 2026-11-11 | no (dev) |
| openapi-typescript | 7.13.0 | typed client generation from the committed OpenAPI document (dev; drift gate) | MIT | 2026-11-11 | no (dev) |

`npm audit --omit=dev` at the R1b scaffold: 0 critical, 0 high, 20 moderate, 1 low (transitive of the RN/Expo toolchain;
recorded per R8-02, re-run at every round close). No package phones home from the installed app (PLT-04): push and any
vendor relay stay behind the disabled IPushProvider seam (D16).
| fake-indexeddb | 6.2.2 | IndexedDB shim so the web-target store's contract tests run under Jest (dev only) | Apache-2.0 | 2026-11-11 | no (dev) |
