# Wrenchwell Technical Architecture - as-built corrections (Run 1)

> **Run 19 pointer (2026-12-10): CLOSED.** The data-model rows were checked in Run 19 and their status (reflected, superseded, still open) is in [run19-drift-record.md](run19-drift-record.md) section 4.B (part 1.4); the technical rows are folded into the v3 Technical Architecture as built; the open item S1 (how migrations are produced) is now [Wrenchwell_PDM_v3.html](Wrenchwell_PDM_v3.html) section 3. Kept as history.

**Date:** 2026-10-31
**Run / branch:** Run 1, build branch `feature/20261030-wrenchwell-run1` (state at commit 9a07e42, end of round R5; R6 in progress)
**Status:** Documentation only. Nothing in this list changes code or the approved architecture files; it records where the build differs from them.

## Purpose

Gate 1 approved the Technical Architecture, the Physical Data Model and the Logical Data Model before code was written. This list compares those documents with what was built in rounds R1 to R5 (and the R6 decisions already taken) and names, for every difference, the decision that made it. It is the input for updating the architecture sources (and, where marked, for an Orchestrator re-approval). Where no decision was recorded, the row says "no decision recorded"; no decision id has been invented.

## Sources

- Gate 1 architecture (repo copies, identical to the product folder):
  - `docs/architecture/Wrenchwell_Technical_Architecture_v1.html` (TA; sections cited as TA s1 to TA s27, anchors `#s1` to `#s27`)
  - `docs/architecture/Wrenchwell_PDM_v1.html` (PDM; anchors `#roles`, `#hierarchy`, `#outbox`, `#tables`, `#migrations`, `#deviations`)
  - `docs/architecture/Wrenchwell_Logical_Data_Model_v1.md` (LDM)
  - `docs/architecture/arch_decisions_brief.md` (decisions A1 to A27 and amendments)
- Decisions D01 to D77: run decision log `the private run decision log (not part of the public repository)` (decision list, R1 to R5 records, R6 Gate 3).
- Built code as on disk in this worktree: `backend/src`, `backend/tests`, `backend/src/Wrenchwell.Data/Migrations/Migrations.cs`, `backend/src/Wrenchwell.Data/Migrations/Sql/*.sql`, `backend/tests/Wrenchwell.Tests.Structural/migrations.lock.json`, `frontend/`, `scripts/`, `tools/pdm-gen/gen.mjs`.

Rows marked **R6, pending integration** describe decisions taken at the R6 Gate 3 whose artifacts are not yet on the branch; they must be re-checked against disk when R6 is integrated.

---

## 1. Schema and migrations

### 1a. Migration groups, PDM section 12 (`#migrations`) against what was built

The PDM plans groups M001 to M012, with "M012 System seed data (idempotent)" and "Later slices add M013 onward (for example S2 work requests, S4 parts ...)". Built groups are registered in `backend/src/Wrenchwell.Data/Migrations/Migrations.cs` and checksummed in `backend/tests/Wrenchwell.Tests.Structural/migrations.lock.json`.

| # | Migration | What the PDM says | What was built (file) | Why | Decision | PDM source to be updated |
|---|---|---|---|---|---|---|
| S1 | M001-M011 | EF Core code-first: "Tables come from the EF model"; pieces EF cannot express are `migrationBuilder.Sql(...)` in the same migration (PDM s12) | Same groups and same tables, but the DDL is generated from the PDM HTML by `tools/pdm-gen/gen.mjs` into `Migrations/Sql/Mxxx_*.generated.sql`, with hand-written `Mxxx_*.controls.sql` (constraint triggers, partitions, functions) beside them; each group runs as a `SqlGroupMigration` over an empty `MigrationDbContext`. EF entity classes are generated from the same source (`Wrenchwell.Data/Generated`) and map tables but are not the DDL source | The PDM is one structured source (114 tables, checks, generated columns, RLS, grants, triggers) that EF cannot express; hand transcription is error-prone. Additive rule and checksum test kept | D01 (also D02: whole schema landed in R1) | Yes: rewrite the s12 method paragraph. Note: re-running `gen.mjs` after the PDM is updated must not rewrite the frozen `*.generated.sql` files (their SHA-256 is locked); later columns stay in their own migrations |
| S2 | Role bootstrap before M001 | "The role bootstrap script runs before M001 and is not an EF migration" (PDM s12, s3 `#roles`) | Idempotent bootstrap in `Wrenchwell.Tools` run as superuser before M001; dev role passwords generated into the scratch folder and read through `*_FILE` settings; database name is required configuration `WW_DB__NAME` with no committed default | Reconciles PDM 3.1 with the kickoff; secrets stay out of the repo | D03, D04 | No (consistent; record the `*_FILE` convention in the TA s17 configuration table) |
| S3 | M012 "System seed data" | A migration group writing rules.record_type, permissions, notification types and templates, import templates, packs, rule sets and default retention policies as ww_owner (PDM s12) | Not a migration. An idempotent seeding step run by every migrate: `Wrenchwell.Data/Setup/SystemSeeder*.cs` with data in `Wrenchwell.Data/Seed/system-seed.json` (called from `Setup/DatabaseSetup.cs`) | Seed rows grow each round without new migrations; keeps rule numbers out of SQL and C# | D19 | Yes: M012 row becomes "system seed step (not a migration)" |
| S4 | M012 number | System seed | `M012_TriggerArgsFix.sql`: fix-forward for M001 trigger functions that failed with no trigger arguments (FOREACH over NULL); M001 untouched | Applied migrations are frozen | D28 (number reuse allowed by D19) | Yes: add M012 TriggerArgsFix |
| S5 | M013 | "Later slices add M013 onward (for example S2 work requests ...)" | `M013_AuditOwnerGuard.sql`: context-scoped ww_owner policy with `WITH CHECK (false)` on audit.audit_event and its partitions, so owner UPDATE/DELETE raises WW001 as PDM s6 expects (QA finding NC-6) | Defense in depth as the PDM states | D29 | Yes: add M013; renumber the "later slices" example (S2 starts after M023) |
| S6 | M014-M017 | Not in the PDM | Do not exist. The lock file lists only existing migrations and records no reservations; neither the decision log nor the R2-R5 relays name what M014-M017 were reserved for. Not determinable from the sources | - | no decision recorded | No (state in s12 that numbers are not contiguous) |
| S7 | M018 | Not in the PDM; `app.data_quality_item.kind` CHECK lists seven kinds | `M018_AssetsDataQualityKinds.sql` (round R4): widens the kind CHECK with `naming_convention` (AST-06, naming convention warnings; see D49) and `date_order` (AST-18, purchase date after install date). Additive | Asset data-quality checks needed two kinds the PDM did not list | no decision recorded (R4 builder change; related to D49) | Yes: add the two kinds to `app.data_quality_item` and the M018 row |
| S8 | M019 | Not in the PDM | Does not exist: an interim `M019` (force_custom_plan) tested the wrong theory for slow closure unlinks and was withdrawn before commit | See S11 | D50 | No |
| S9 | M020 | `platform.import_template.target_kind` CHECK: asset_classes, locations, assets, meters, meter_readings | `M020_ImportHierarchyKind.sql`: widens target_kind with `asset_hierarchy` (parent links by external key or tag, loaded after all assets exist). Additive | The R5 relay asked for a hierarchy template; a separate kind lets parents load after assets (import order) | D57, D67 | Yes |
| S10 | M021 | `app.label_format` has page size and grid only | `M021_LabelFormatGeometry.sql`: nullable `margin_top_mm`, `margin_left_mm`, `gap_x_mm`, `gap_y_mm`; `qr_error_correction` (default M) and `quiet_zone_modules` (default 4); unique index `uq_label_format_name` on (org_id, lower(name)) so baseline formats seed idempotently. Additive | A printed sheet could not line up with real label stock without margins and gaps | D69 | Yes |
| S11 | M022 | Not in the PDM | Does not exist. Reserved for R5c (documents, warranties, parts list, cost, class defaults: dev_status R5 Gate 3) and not needed: the parts list kept the PDM/LDM shape (description, quantity, note, empty part link) instead of adding manufacturer part number and unit columns. Orchestrator ruled at R6 Gate 3: keep the shape, no columns in S1 | Architecture governs where the R5 brief differed | D65 (ruled at R6 Gate 3) | No |
| S12 | M023 | `app.meter` has no rollover value; `app.meter_reading` unique (org_id, meter_id, observed_at, source_ref) | `M023_MeterRollover.sql`: `app.meter.rollover_value numeric(20,6)` (cumulative meters only, CHECK), and index `ix_meter_reading_source_ref` on (org_id, meter_id, source_ref) so a replay under the same key with a different payload is found whatever the observed time and refused (409). Rollover = lower cumulative reading that fits a wrap past rollover_value within half the register; otherwise a decrease needing a reason; readings never updated | AST-22 / PLT-34 rollover and idempotent readings | D63 (accepted by the Orchestrator at R6 Gate 3) | Yes: record the column and index (D63 says so) |

### 1b. Other schema and data differences

| # | Gate 1 statement | As built | Reason | Decision | Follow-up |
|---|---|---|---|---|---|
| S13 | PDM s12 M012 seeds "platform default retention_policy rows" | No default retention period is seeded (`Seed/system-seed.json` holds record types, not policies). A record type with no approved policy is never stamped and is kept; screens say "No policy set: records are kept"; periods come only from approved policy versions | Regulatory periods are not the build's to choose (PLT-37); mockups mark periods as rule data with no value | D32 | Update PDM s12 seed list |
| S14 | PDM s2 / column notes: `created_by` may be "the reserved system actor" (no value given); `role_permission.granted_by` and similar are FKs to app_user | Fixed UUIDv7 constant `SystemActor.Id` = `01900000-0000-7000-8000-000000000001` (`backend/src/Wrenchwell.SharedKernel/Core.cs`); each organization gets a deactivated, credential-less app_user row with that id at provisioning, hidden from user lists | Baseline grants need a grantor that satisfies the FK | D13, D22 | Update PDM s2 with the value and the per-org row (irreversible once data exists) |
| S15 | PDM s5 (`#hierarchy`) closure tables; unlink method not specified | Closure unlink on location move and asset re-parent is a single-table delete keyed by id arrays read first (no semi-join) | A semi-join plan on stale statistics took 25 s for a 500-node move | D50 | None (implementation detail); optionally note in PDM s5 |
| S16 | Arch brief A24: meter_reading idempotent natural key (meter, reading_at, source) | Idempotency key is `source_ref` (see S12) | D63 builder choice, accepted | D63 | Covered by S12 |
| S17 | PDM `app.notification_preference`: one quiet-hours window per user and type | Built as the PDM states (one window); the mockup shows two | Table holds one | D46 | None (architecture governs; mockup difference only) |

---

## 2. Modules and projects

| # | Gate 1 statement | As built | Reason | Decision | Follow-up |
|---|---|---|---|---|---|
| M1 | TA s4: 15 module projects (Tenancy, Identity, Access, Audit, Retention, Rules, Notifications, Imports, Files, Assets, Labels, Config, Exports, Operations, Platform), inventory rows C-007 to C-021 (TA s27) | 18 module projects in `backend/src`: the 15 plus `Wrenchwell.Modules.Catalog` (asset classes, criticality, downtime rates, naming convention), `Wrenchwell.Modules.Locations` (location tree, location types) and `Wrenchwell.Modules.Meters` (meters, readings, history), each with a `.Contracts` sibling. Documents, warranties and the parts list live in `Wrenchwell.Modules.Assets` (`Documents.cs`, `Warranties.cs`, `BillOfMaterials.cs`); badges live in Identity (`BadgeService.cs`) | Split followed the R4/R5 builder areas (D48 structure vs assets; R5d meters) | no decision recorded for the three extra modules (D06 covers only when a module project is created; D69 places badges in Identity) | Update TA s4 module list and TA s27 inventory; Orchestrator to confirm the module split |
| M2 | TA s4: hosts (Api, Worker, Tools) reference all modules | Shared composition root `backend/src/Wrenchwell.Hosting` (registration per area: `WrenchwellServices.cs`, `*Registration.cs`) used by API, Worker, Tools and tests; hosts never reference each other | One registration path | D21 | Add Hosting to TA s4 |
| M3 | TA s4 dependency rule: a module may reference SharedKernel, its own project and other modules' .Contracts | `backend/tests/Wrenchwell.Tests.Structural/ModuleReferenceTests.cs` also allows `Wrenchwell.Data` and `Wrenchwell.Packs.Contracts` for module projects | Data holds the DbContexts ("Only Wrenchwell.Data opens connections", TA s4) | no decision recorded | Reword TA s4 rule to match the structural test |
| M4 | TA s9: extension points `IDeadlineClock`, `ILeakRateCalculator`, `IInspectionIntervalPolicy`, `IInspectionTemplateProvider`, `IRetentionDefaultsProvider`, `IKpiDefinitionProvider`, `IPermitHardStopPolicy`, `ITimelineSource` in Packs.Contracts | `backend/src/Wrenchwell.Packs.Contracts/PackContracts.cs` defines `IPackExtension`, `IRuleValues`, `IDeadlineClockExtension`, `IReadingCalculationExtension` (covers leak rate), `IMaximumIntervalExtension`; `ITimelineSource` is in `Wrenchwell.Modules.Assets.Contracts/TimelineContracts.cs` (modules register timeline sources) | Code comment cites "panel review R-14" | no decision recorded | Update TA s9 list or restore the missing seams when their slices arrive; Orchestrator to confirm |
| M5 | TA s9: packs read from a configured folder "at start" | Pack content loaded by `Wrenchwell.Tools` (`migrate` and `load-packs`, `Packs:Folder`) as ww_owner; the API never holds owner credentials; extension assemblies load per pack in their own AssemblyLoadContext | PDM: migrate image loads packs; least privilege | D35 | Update TA s9 |
| M6 | TA s11: each importer is a plug-in implementing `IImporter`; large files run in the Worker | Seam is `IImportTemplate` (`Wrenchwell.Modules.Imports.Contracts/ImportContracts.cs`), templates live in owning modules (Catalog, Locations, Assets, Meters); dry run = savepoint rolled back; commit synchronous; undo covers created records only (retire/close) | Contract-first seam for four parallel builders | D56, D67 | Update TA s11 names |
| M7 | TA s11: "Large files run in the Worker" | All imports run synchronously in one request through the per-row service path (same validation as the UI); about 2 minutes per 5,000 assets, within the 300 s threshold | A bulk path would weaken validation | D68 (accepted by the Orchestrator at R6 Gate 3; background import for larger files is follow-on F1) | Update TA s11 to state S1 behaviour and F1 |
| M8 | TA s4 boundary rule (modules use other modules through .Contracts) | Asset structure reads stay in the Assets module (`DbAssetStructureReader` over the shared context) instead of an adapter over `ILocationDirectory` / `IAssetClassCatalog` | Same tables and rule, both tested; adapter deferred until a second consumer | D51 | Track as debt; no TA change if the adapter is built later |
| M9 | Naming convention (Catalog) one field, TA silent on syntax | One syntax: the Catalog placeholders (`{site}`, `{location}`, `{class}`, `{manufacturer}`, `{model}`, `{n..nnnnnn}`); asset builder's `#/?/*` pattern removed; asset saves call `INamingConvention` (`Wrenchwell.Modules.Catalog/NamingConvention.cs`) | Two syntaxes would let a class pass validation yet warn differently | D49 | None |
| M10 | TA s5.4: operator console reads and writes only the platform schema through ww_operator; a tenant-side effect (first admin) is a provisioning_request row executed by the Worker under the org's context | Operator tenant-side effects (baseline, first-admin invitation, usage refresh, export, purge) run synchronously in the API host through IUnitOfWork as the system actor with actor kind operator; operator console shows times in UTC with the zone named | Builder R3o choice, accepted | D46 | **Re-approval candidate**: changes the TA s5.4 isolation path for operators (see Items for the Orchestrator) |
| M11 | TA s12: `IFileStore`, local implementation at `/data/files/<org_id>/<yyyy>/<file_id>` under the data volume | `IFileStore` (put/get/exists, no delete) in `Wrenchwell.Modules.Files.Contracts/FilesContracts.cs`; local store at `Files:Root` (required setting, no default path) in `Wrenchwell.Modules.Files/FileService.cs`; minimal module first for export outputs, upload rules with documents in R5 | Exports needed stored files with hashes in R2 | D36 (R5c built documents on it) | Update TA s12 setting name |
| M12 | TA s12 path layout `<org_id>/<yyyy>/<file_id>` | Key is `{org_id}/{yyyy}/{mm}/{file_id}` (`FileService.cs`) | Month segment added | no decision recorded | Update TA s12 (minor) |
| M13 | TA s12: content type allow-list and size limits "from configuration" | Allow-list and size come from rule data (`platform.operational_defaults`, organization version first): PDF, PNG, JPEG, CSV, TXT; DWG refused until rule data changes; documents attach to assets only | PDM M012 seeds the allow-list as rule data; R5c choice accepted | D65 | Update TA s12 wording |
| M14 | TA s12: "an antivirus hook interface (no implementation)" | No antivirus or scan-hook interface exists in the Files module (no match in `Wrenchwell.Modules.Files*`). D36 stated the "scan hook" would arrive with documents in R5; R5c did not add it | - | no decision recorded | Orchestrator: add the hook interface or record a deferral |
| M15 | TA s10: "no secrets in bodies" | Notification bodies that carry a secret (the one-time invitation link) are stored encrypted with Data Protection; only email delivery decrypts; the inbox shows a notice | Link sat in plain text in app.notification (Tier 1 candidate, fixed) | D44 | Update TA s10 to state the encrypted-body rule |
| M16 | TA s10: invitation links are emailed | Until email delivery existed (R3) invitations showed a one-time accept link to the inviting administrator | Lets the invite flow be demonstrated | D27 | Check whether still active after R3; TA unchanged if not |

---

## 3. Security and identity

| # | Gate 1 statement | As built | Reason | Decision | Follow-up |
|---|---|---|---|---|---|
| I1 | TA s1/s6.1/s24: ASP.NET Core Identity core behind IIdentityService | `PasswordHasher<object>` (PBKDF2) from the shared framework only, behind IIdentityService with own stores on the PDM tables (`Wrenchwell.Modules.Identity/SignInService.cs`); lockout, history and policy from rule data | PDM owns the identity tables; full Identity stores would duplicate them | D07 | Update TA s6.1 / s24 |
| I2 | TA s6.1/s24: TOTP on a vetted OTP library (Otp.NET) | Own RFC 6238 code on System.Security.Cryptography, tested with the RFC vectors; Otp.NET not adopted | Removes a [U] licence; about 60 lines | D08 | Update TA s6.1 / s24 |
| I3 | TA s6.1: session cookie with `__Host-` prefix, Secure | `__Host-ww_session` when TLS is on, `ww_session` on the plain-http dev stack (operator: `__Host-ww_operator` / `ww_operator`); `backend/src/Wrenchwell.Api/Infrastructure/Pipeline.cs`, `OperatorAuth.cs` | `__Host-` requires Secure; dev stack is http on 127.0.0.1 | D09 | Update TA s6.1 |
| I4 | TA s6.1: antiforgery token in a readable cookie echoed in a header, Origin check | Double-submit cookie `XSRF-TOKEN` echoed in `X-XSRF-TOKEN`, fixed-time compare, plus Origin check; not ASP.NET antiforgery tokens bound to identity (`Pipeline.cs`) | Survives the identity change at sign-in; Angular HttpClient supports it natively | D20 (refines D09) | Update TA s6.1 |
| I5 | PDM open point: "Pre-authentication organization resolution ... is a Backend/UI decision" | Organization comes from the route query (`?org=code`) or the configured default organization; the sign-in form has no organization field | Mockup scr-idn-signin shows email and password only | D10, revised by D26 | Record in TA s6.1 |
| I6 | TA s6.1: OIDC with `Microsoft.AspNetCore.Authentication.OpenIdConnect` against the licensee's IdP; JIT provisioning off by default | `OidcExternalLoginProvider` (`Wrenchwell.Modules.Identity/Federation.cs`) built on the protocol types of that package (OpenIdConnectMessage, JsonWebKeySet, JsonWebTokenHandler) against the organization's configured endpoints; no discovery document fetch; never creates users. It is the single documented outbound HTTP client (`docs/security/egress.md`); the egress scan allows it and RFC 2606 placeholder hosts, and its negative control uses a real CDN host | OIDC is the PLT-14 build; the scan must neither ban it nor go blind | D46, D45 | Update TA s6.1 and s15 |
| I7 | TA s6.1 PLT-53: badge QR with opaque revocable token plus 4-6 digit PIN, attempts limited per user and per device, constrained permission set, MFA exemption flagged for the Orchestrator, sessions short and device-bound | Badge code random, only SHA-256 stored; PIN hashed; lockout per badge until admin reset or `badge.lockout_minutes` (1440); badge only for users whose only role is Operator and Driver; session ended if roles widen; every sign-in audited (`BadgeService.cs`). Exemption as pre-ruled in trigger spec section 4 | Pre-ruled exemption for this role only | D61, D69 | Update TA s6.1 (per-badge lockout replaces per-user/per-device wording; device binding not verified in this pass) |
| I8 | TA s6.1: MFA required for password sign-in except the badge path | R5b found Operator and Driver users signing in with a password skipped MFA; fixed so MFA is required (red log recorded) | PLT-53 AC8; Tier 1 candidate | D70 (Tier 1 accepted by the Orchestrator at R6 Gate 3) | None (built now matches TA) |
| I9 | TA s6.1/s24: passkeys via Fido2NetLib as a Should-follow | Not built; Fido2NetLib not referenced (`app.passkey` table exists from M004) | Deferral is allowed by the TA (Should-follow) | no decision recorded (deferral permitted by TA s6.1) | Record the deferral |

---

## 4. Frontend

| # | Gate 1 statement | As built | Reason | Decision | Follow-up |
|---|---|---|---|---|---|
| F1 | TA s4: Angular workspace with `projects\wrenchwell-web` plus libraries `projects\ww-core` and `projects\ww-ui` | One Angular application in `frontend/` with `src/app/core`, `src/app/shell` (shared UI, `ui.ts`) and `src/app/features/*`; grid wrapper on MatTable + MatPaginator with server paging and `app.user_grid_preference` | Simpler build; same boundaries by folder and lint path rules | D11 (grid: D16) | Update TA s4 |
| F2 | TA s14/s15/s24: self-hosted Material icon font (`material-icons`) bundled in the web image | No icon font; text and HTML entities as in the mockups | The icon font licence was [U]; no CDN allowed | D23 | Update TA s14, s15, s24 |
| F3 | TA s24: Angular Material and CDK as the component library | Global design system is the mockup stylesheet (`frontend/src/styles/ww.css`, from `design/ui-spec/assets/mockups.css` minus scaffolding) with native form controls styled `ww-*`; Angular Material used for dialogs (and menus, snackbars) | Mockups are the sole UI source; still one control library | D24 | Update TA s24 / s26 |
| F4 | TA s21/s23: dev web on 4400 via `npx ng serve` | `scripts/serve-static.mjs` (Node built-ins only, file log, `/healthz`, proxies `/api` to 5400) serves the production build; `ng serve` never used (stack rules) | Kickoff rule, no dependency | D12 | Update TA s21 / s23 commands |
| F5 | TA s5.1 / brief A22: site time zone for display | Every instant on staff screens shown in the organization's IANA time zone with the zone label (Intl.DateTimeFormat); business dates as sent; operator console in UTC with the zone named | Standards Guide C5 (entity-local, labelled) | D38 (operator console: D46) | Update TA s5.1 wording (organization zone, site zone where a screen is site-bound) |
| F6 | TA s1 / UI strings, Standards Guide C4 | Strings in a typed resource file (`frontend/src/app/core/i18n.ts` and `core/strings`) through a pure pipe; Intl formatters; no `@angular/localize` toolchain | C4 without the extraction toolchain | D15 | None (TA does not prescribe the toolchain) |
| F7 | TA s4/s23: e2e in `frontend\e2e` with Playwright | `frontend/e2e` (Playwright Test), headed single worker with pacing helper | Stack rules s3 | D18 | None (consistent) |

---

## 5. Printing and scanning

| # | Gate 1 statement | As built | Reason | Decision | Follow-up |
|---|---|---|---|---|---|
| P1 | TA s1 (A16) / s13: no PDF; print-ready HTML with print stylesheet | Same: no PDF library. Printed output is HTML with print CSS (sheets and labels at exact page sizes) produced by the app, **plus ZPL text** for label printers at 203 dpi (`Wrenchwell.Modules.Labels/LabelDocuments.cs`, `ZplDotsPerMm = 8`) | No spend, no new licence, works offline; browsers print to PDF | D58 (ZPL: D69) | Update TA s13 to add ZPL output |
| P2 | TA s13/s24: QR via QRCoder (MIT); Code 128 own encoder; scan decoder fallback zxing-wasm (or @zxing/browser) | QRCoder (referenced in backend csproj); own Code 128 encoder (`Wrenchwell.Modules.Labels/CodeRenderer.cs`); decoder: native BarcodeDetector where present, otherwise **jsQR 1.4.0** (Apache-2.0) bundled as a lazy chunk (`frontend/src/app/features/labels/scanner.ts`, `frontend/package.json`). zxing-wasm not adopted. jsQR decodes QR only, so Code 128 by camera depends on the browser's BarcodeDetector; typed code always available | PLT-04 no egress; licence recorded at adoption | D59, D69 | Update TA s13 / s24; note the Code 128 fallback gap |
| P3 | TA s13: label encodes `https://<host>/a/<code>` | Payload `{PublicBaseUrl}/a/{shortCode}` or the bare short code; labels carry the permanent short code, a tag-only code is refused; scan resolves short code and old tags only within the organization, site-scope miss is 404 | Relay rule, AST-24/AST-05 | D60, D69 | Update TA s13 |
| P4 | TA s13: real-device scanning "not walked" until a human records it | Same; physical phone scan matrix, torch, Code 128 by camera, sheet alignment and ZPL on a real printer are owed (`docs/scanning-verification.md`) | No devices on the build machine | D73 | None (consistent; owed manual check) |

---

## 6. Operations and packaging

| # | Gate 1 statement | As built | Reason | Decision | Follow-up |
|---|---|---|---|---|---|
| O1 | TA s14/s24: web image is nginx (reverse proxy and static server) | Caddy (Apache-2.0) terminating TLS with licensee certificates (or an internal CA option), serving the static build and proxying `/api`; no ACME call by default. **R6, pending integration** (no `deploy/` folder on the branch yet) | PLT-04; permissive licence | D76 | Update TA s14 / s24 after R6 |
| O2 | TA s15: egress-deny compose network with DNS sinkhole and packet capture during first run, login, import, notification | Images built and `docker compose config` validated; no-egress runtime proof runs the packaged binaries on the host with outbound connections sampled per process during an E2E group, plus static scan of image filesystem and publish output; DNS sinkhole and packet capture documented in the runbook for the licensee. **R6, pending integration** | Rules forbid `docker compose up` from a worktree; host memory short | D74 | Update TA s15 after R6 |
| O3 | TA s14: restore into a clean environment with a successful login is a release-checklist test | Restore test runs for real into `wrenchwell_20261030_run1_restore` in the run Postgres container from a backup taken by the new backup script, verified by row counts per table, audit chain verify and an API smoke. **R6, pending integration** | Clean environment within the allowed container | D75 | Confirm against TA s14 after R6 |
| O4 | TA s4/s23: `scripts\dev` (db-reset, dev-up, seed, test-all), `scripts\ci` (scan-deps, url-scan) | `scripts/dev/db-reset.ps1`, `scripts/dev/stack.ps1`, `scripts/dev/ww-env.ps1`; no `scripts/ci`. Seeding is a Tools command (D17); the URL/egress scan is a structural test (`backend/tests/Wrenchwell.Tests.Structural/NoEgressAndNoLicenceTests.cs`, D45); dependency scan run by hand at R6 | - | no decision recorded for the script layout (seed: D17; scan as test: D45) | Re-check after R6a packaging scripts land; update TA s4 / s23 |
| O5 | TA s23 reset command `scripts\dev\db-reset.ps1 -Database ...` | Same, and every script refuses to run without the database name | Kickoff rule | D04 | None |
| O6 | TA s21: Worker 5401 health only; API 5400; web 4400 | Same ports (API 5400, Worker 5401, static web 4400) | - | - | None (consistent; listed for completeness, not counted) |

---

## 7. Testing

| # | Gate 1 statement | As built | Reason | Decision | Follow-up |
|---|---|---|---|---|---|
| T1 | TA s4/s22: 14 test projects (Unit, Isolation, Structural, AuditRetention, Identity, Platform, Assets, Imports, Notifications, Rules, Api, Migration, BackupRestore, Egress, Volume) | Three projects: `Wrenchwell.Tests.Unit`, `Wrenchwell.Tests.Integration` (namespaces/folders Api, Assets, Audit, Config, Identity, Imports, Isolation, Labels, Locations, Meters, Notifications, Operations, Operator, Records, Rules, plus xUnit traits), `Wrenchwell.Tests.Structural`. Volume tests sit in Integration (`Locations/LocationVolumeTests.cs`, `Meters/MeterVolumeTests.cs`, `Imports/ImportVolumeAndSeedTests.cs`) | Fewer projects, faster build; every TA s22 suite present as a namespace | D05 | Update TA s4 / s22 |
| T2 | TA s22: migration, backup/restore and egress suites as release gates | Migration: `MigrationLockTests.cs` (checksums) plus a structural guard that every SQL group has a discoverable migration (added after a merge dropped `[DbContext]` on M020/M021). Egress: structural static scan and `Integration/Operations/NoEgressTests.cs`; packaged runtime proof per O2. Backup/restore: per O3. **Backup/restore and packaged egress are R6, pending integration** | - | D05, D71, D74, D75 | Re-check after R6 |
| T3 | TA s4: `pack-fixtures\` test pack at the repo root | No `pack-fixtures` folder at the repo root; pack loading is covered in `Integration/Rules/RulesAsDataTests.cs` (fixture location not verified in this pass) | - | no decision recorded | Update TA s4 to name the fixture location |

---

## Count

61 numbered rows (S1-S17, M1-M16, I1-I9, F1-F7, P1-P4, O1-O5, T1-T3; O6 is unnumbered for counting). Eight of them are consistency notes, where the build matches the Gate 1 text or only refines it, and they are not counted as differences: S2, S16 (duplicates S12), S17, I8 (fixed back to the TA), F6, F7, P4, O5. That leaves **53 differences**. **10** of them have no recorded decision.

## Items for the Orchestrator

### Differences with no recorded decision

1. **S6** - Migration numbers M014-M017 are unused; what they were reserved for cannot be determined from the lock file, the decision log or the relays.
2. **S7** - `M018_AssetsDataQualityKinds` (data-quality kinds `naming_convention`, `date_order`) was added in R4 without a decision id.
3. **M1** - Three module projects not in TA s4 (Catalog, Locations, Meters); TA module count and inventory C-007 to C-021 no longer match.
4. **M3** - Module dependency rule in the structural test allows `Wrenchwell.Data` and `Wrenchwell.Packs.Contracts`, wider than the TA s4 wording.
5. **M4** - Pack extension points differ from TA s9 (three generic extension interfaces instead of seven named ones; `ITimelineSource` moved to Assets.Contracts).
6. **M12** - File store key adds a month segment (`{org}/{yyyy}/{mm}/{file_id}`).
7. **M14** - The antivirus/scan hook interface required by TA s12 (and promised for R5 by D36) does not exist.
8. **I9** - Passkeys (Fido2NetLib) not built; permitted by TA s6.1 as Should-follow, but no deferral is recorded.
9. **O4** - Script layout differs from TA s4/s23 (no `scripts/ci`, different dev script names); re-check after R6a.
10. **T3** - No `pack-fixtures` folder at the repo root as TA s4 shows; fixture location to be named.

### Where the architecture should be re-approved rather than only edited

- **M10 (D46)** - Operator tenant-side effects run synchronously in the API host through IUnitOfWork as the system actor, instead of TA s5.4's provisioning_request row executed by the Worker under the org's context with the operator console confined to the platform schema via ww_operator. This changes an isolation path that Gate 1 approved; it should be re-approved explicitly.
- **S1 (D01)** - The DDL source is the PDM via a generator, not the EF model as PDM s12 states. The method change is reversible only before release; the PDM s12 text and the generator's frozen-output rule should be re-approved together.
- **S13 (D32)** - No default retention policies are seeded, contrary to PDM s12 M012. Consistent with the domain rules, but it changes the seed contract the PDM approved.
- **M7 (D68)** - Synchronous import replaces "large files run in the Worker"; already accepted at R6 Gate 3 with follow-on F1 - the TA s11 text should record the S1 limit.
- **P2 (D59, D69)** - jsQR replaces zxing-wasm; jsQR is QR-only, so camera Code 128 needs the browser's BarcodeDetector. Confirm this is acceptable for AST-05 scanning.
- **O1, O2, O3 (D76, D74, D75)** - R6 decisions not yet on the branch; re-check this list when R6 is integrated.

### PDM source updates required

S1 (method text), S3, S4, S5, S7, S9, S10, S12 (with S16), S13, S14: update `Wrenchwell_PDM_v1` source (and, through `tools/pdm-gen`, the generated EF entities) without regenerating the frozen migration SQL files.

## Routes (recorded 2026-10-31, Orchestrator live walk W4)

| Item | Gate 1 / ui-spec | As built | Decision |
|---|---|---|---|
| SCR-IDN-013 password reset | `/password/forgot and /password/reset/:token` | `/password-reset and /password-reset/:token` | D78 |
| SCR-IDN-015 MFA enrolment | `/account/mfa/enrol` | step inside sign-in, no route | R1 sign-in design (D-none; recorded here) |

## Run 2 changes to the Physical Data Model (recorded 2026-11-02, Run 2 Round E)

Documentation only: the PDM html (`Wrenchwell_PDM_v1.html`) is not edited. The Run 2 Architecture Addendum
(`Wrenchwell_Run2_Architecture_Addendum_v1.md` section 3) announced the physical changes; this table records what was
built. All three migrations are hand-written SQL groups (`backend/src/Wrenchwell.Data/Migrations/Sql/`), registered in
`Migrations.cs` and locked in `backend/tests/Wrenchwell.Tests.Structural/migrations.lock.json`; all are additive.
Generated reference: `docs/data-dictionary/` (`node tools/schema-doc/gen.mjs`).

| # | Migration | Change | Item, decision | PDM source to be updated |
|---|---|---|---|---|
| R2-P1 | M026_PasskeyFactor | `app.passkey` (existing, M004): five columns `transports text[]`, `aaguid uuid`, `backup_eligible`, `backed_up`, `uv_initialized` (booleans, default false); unique index `ux_passkey_credential_global` on `credential_id` across organizations (the per-organization `uq_passkey_credential` stays). No grant or RLS change (ENABLE + FORCE, SELECT/INSERT/UPDATE for ww_app). The user handle is derived, not stored | C-02, D3 | Yes: `app.passkey` columns and index. Closes I9 above (passkeys are now built) |
| R2-P2 | M027_SamlFederation | `app.identity_provider`: five SAML columns `saml_idp_certificates` (PEM, up to 64 KB), `saml_name_id_format`, `saml_metadata_xml` (up to 512 KB), `saml_clock_skew_seconds` (0 to 300, default 120), `saml_sign_authn_requests` (default false; signing is not built); CHECK `ck_identity_provider_saml_fields` for `protocol = 'saml2'`. New table `app.saml_assertion_seen` (tenant-owned, FORCE RLS, unique (org_id, identity_provider_id, kind, value); ww_app SELECT, INSERT, DELETE; no UPDATE) | C-01, D1, D2 | Yes: the identity_provider columns and the new table (a technical table with DELETE allowed: no retention class) |
| R2-P3 | M028_Custody | `app.asset_class.is_portable boolean NOT NULL DEFAULT false`. New table `app.custody_record` (LDM W7 Custody Record): tenant-owned, FORCE RLS, org-scoped foreign keys to asset, site, location and users; partial unique index `ux_custody_open_asset` (one open record per asset); `tg_custody_returned_freeze`; `tg_reject_delete`, `tg_reject_truncate`; ww_app SELECT, INSERT, UPDATE; record type `custody_record` follows the asset (retention-governed, never deleted) | AST-30 / INV-29, D12 | Yes: the class column and the new table |

**Migration numbering (Gate 3 ruling F3: numbers by build order).** M026 passkey, M027 SAML, M028 custody. The
documents of the delivery say otherwise and were not edited: the addendum section 3 lists M026 custody and M027
passkey plus SAML (and M028 "only if needed"); the Identity and Access v2 addendum puts the passkey columns under M027;
the Custody functional spec (`docs/prebuild/FunctionalSpec_Wrenchwell_Custody_v1.md`) names M026. The migration
files' header comments record the renumbering. F3 is not yet a row in `docs/requirements/run2-decision-register.md`
(checked 2026-11-02).

**Also changed by Run 2 without a migration:** the system seed (`Seed/system-seed.json`) gains the permission area
`custody`, the record type `custody_record`, four custody notification types and templates and the rule set
`assets.custody`; the Config baseline gains the list "Custody condition" (good, fair, worn, damaged), stored on the
record as the code. Existing organizations receive the custody grants and the list from the Worker's one-time
baseline upgrade (fork F16, `TenantBaselineUpgrades.cs`), not from a migration.

**Difference from the Identity addendum found 2026-11-02:** the addendum (section 2.4) says expired
`app.saml_assertion_seen` rows are removed by the organization job cycle. `SamlSignInService.PurgeExpiredAsync`
exists but no job calls it, so rows are kept. Not a schema difference; listed for the Developer.
