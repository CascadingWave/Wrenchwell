---
id: REC-28
title: "Authority checks on every operation, with a generated per-operation test"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R2"
status: Resolved
source: "F3 file row REC-28 (S11 11.10(d), (g)); PLT-16; PLT-22; grounding G2 (REC-28); Addendum PD10"
tag: PARTIAL
decisions: ["PD10", "Run 9 R3-FIX2 (fail closed denial rows)"]
owner-overlap: "REC-19 (owner only), REC-27 (meaning authority), every route of Pack D rounds R1 to R8 (the theory covers them)"
screens: ["none (test)"]
components: ["AuthorityTheoryTests (Tests.Integration)", "EndpointDataSource", "RequirePermissionAttribute", "AreaActions", "security.access_denied"]
---

# REC-28 - Authority checks on every operation

## Requirement

**Authority checks on every operation.** Server-side checks confirm that the caller may use the system, sign, alter a record, or perform the operation, at every call, including the API and export. Hiding a button is not a check. A refused attempt is logged with user, record and time. Acceptance: an automated test calls each pack operation with a user lacking the permission and gets a refusal and a log row; the test list is generated from the permission table so a new operation without a test fails the build. Priority: Must (Pack-1). Source: 11.10(d), (g); PLT-16; PLT-22.

## Grounding

Tag: PARTIAL (checks and denial rows built; the generated per-operation test is not).

- Every endpoint must carry an access marker: `EndpointMetadataTests.O10` (`tests/Wrenchwell.Tests.Structural/EndpointMetadataTests.cs:18-30`; it lives in the Structural project).
- Denials write `security.access_denied` with method, path, status and `permission` (and `site_id`) in an own unit and FAIL CLOSED (`Wrenchwell.Api/Infrastructure/Pipeline.cs:339-375`); repeated sensitive denials raise `security.unauthorized_use` (`Modules.Identity/IdentityR3.cs:126-149`, per grounding).
- The permission table is `AreaActions` (`Modules.Access.Contracts/AccessContracts.cs:118-266`) and the committed `docs/api/openapi.v1.json` carries `x-ww-permission` (per grounding). Existing per-area matrices are hand written; no generated matrix was found (grep of `PermissionMatrix`, `AccessMatrix`).
- Handlers re-check at the service (record signing `RecordSigning.cs:239`).

## Design

No production code. `AuthorityTheoryTests` in `Tests.Integration/Run15`: take `EndpointDataSource`; select every endpoint with `RequirePermissionAttribute`; join `AreaActions`; for each route call it as a user whose role holds every permission EXCEPT that one (at the route's site when site bound), with unknown-id placeholders and an empty JSON body. Assertions: 403 (the check runs before the id is read), exactly one `security.access_denied` row whose payload `permission` equals the key, nothing written. Routes marked `SignedIn` only are asserted to need no permission and are listed explicitly. Routes whose binding fails before authorization are listed in `AuthorityTheoryExclusions.json` with a reason; the list is asserted at most 5 percent of the routes. A new route or verb without coverage fails the build. Scope for the pack: pack_records, records, signatures, users, devices, security contact, attestation, step-up setting, credential reset, pack settings, export and API-key paths. A generated variant checks that an id belonging to another organization answers 404 on every id-bearing route.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Platform lens (Priya Nair persona): generate the list from the permission table so a new operation cannot be forgotten, and test the test with a weakened handler [SME]. Records lens (Walter Fontaine persona): a refused attempt with user, record and time is the evidence [SME].

## Acceptance

### REC-28-AC1: every permission route refuses a caller who lacks only that permission
- **Given** the host's endpoint list, the permission table and a user per route holding every permission except the route's
- **When** the generated theory calls every route in the pack scope
- **Then** each answers 403 with one `security.access_denied` row naming the missing permission (and site where site bound), nothing is written, and the exclusion list is within its cap

### REC-28-AC2: a new route or verb without coverage fails; a weakened handler is caught (negative)
- **Given** a test host registering a new route with a marker but no entry in the theory's scope, and a copy of one handler with its permission marker removed
- **When** the structural and generated tests run
- **Then** the first fails the build (uncovered route), and the second is caught by `O10` and by the theory (the call succeeds where a 403 is expected)

### REC-28-AC3: a role removed while the signing screen is open, and the denial audit fails closed (concurrency)
- **Given** Marcus Lee with the screen open and his role revoked, and the denial audit unit forced to fail
- **When** Marcus posts a signing, then an unrelated denied call runs with the audit forced to fail
- **Then** the signing is refused with a row (the check runs per request); the forced audit failure answers 500, never a clean 403

### REC-28-AC4: tenant isolation across every id-bearing route
- **Given** a valid user of Alpha and Bravo ids for records, users, settings and attestations
- **When** the generated variant calls every id-bearing route in scope with the Bravo ids
- **Then** every call answers 404 (the unknown-id body), nothing is written in either organization, and an export through a service-account key lacking `export` is refused and audited; control: the same calls with Alpha ids and the right permission answer 200 or 204

## Resolution (Run 15 R2)
Resolved in the Run 15 R2 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R2 STOP IDLE); evidence: tests REC28_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
