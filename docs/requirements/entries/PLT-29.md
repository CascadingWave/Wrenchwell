---
id: PLT-29
title: "Documented, versioned REST API (versioning policy, deprecation headers, OpenAPI document)"
module: "Platform (PLT) - API"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R4, commits 6baaf00 (backend) and the R4b commit (K323-K334): built and verified red then green (R4 integration, structural, vitest, E2E run6-r4 4/4 with 0 failed requests on 16 page checks; affected chains run6-r1/r2/r3 and Run 5 green). Partial items as written in the change set section 6 and the register (no PDF; webhook push disabled by design (RS6); BI views installed mode only and organization-wide (RS8); sandbox created by the operator only (RS7); people not imported (invitations manual)). Disposition: resolved, integration and E2E verified; owed manual check: the webhook create in a real browser (K334)."
source: "Business_Requirements/cmms-business-requirements-H-platform.md:73 (PLT-29); Runs/Run6/work/grounding_B.md section 3 PLT-29; grounding_A.md 2.4, 2.5, 4.1; Addendum Run 6 D16, D25, D22, RS1"
parent: "PLT-29 (Module H). Round R4. Must (1a). No tier gating."
decisions: ["D16", "D25", "D3", "D22", "RS1"]
owner-overlap: "PLT-20 and PLT-21 (keys and service accounts, S1, exist), PLT-22 (key use audited, exists), PLT-40 (data dictionary), RPT-24 (the report and KPI read endpoints are built there and appear in this document), PLT-30 (events endpoint), PLT-32 (sandbox key prefix), PLT-49 (rate limits)"
screens: ["scr-api-docs"]
components: ["docs/api/versioning.md", "DeprecationEndpointFilter", "OpenApiDocument (first-party Microsoft.AspNetCore.OpenApi or the generated fallback)", "docs/api/openapi.v1.json", "GET /api/v1/openapi.json", "licence register row", "EndpointMetadataTests (extended)"]
---

# PLT-29 - Documented, versioned REST API

## Requirement

Source text (Module H, controlling): "**Documented, versioned REST API** for every major record; **no tier gating**. The API is the BI access path (RPT-24); API key use is audited (PLT-22)."

What exists (grounded, `grounding_A.md` 2.4, 2.5): one group `/api/v1` (`backend/src/Wrenchwell.Api/Program.cs:37`), `ApiKeyMiddleware` with the `X-Api-Key` header only (`Api/Infrastructure/Pipeline.cs:159-205`), service accounts and keys with scopes limited to the machine verbs view, create, edit, export (`Modules.Identity/ServiceAccounts.cs:43`), per-organization and per-client rate limits with 429 and Retry-After (`Api/Infrastructure/RequestLimits.cs:26-53`, `Program.cs:29-30`), RFC 7807-style errors (`ProblemMiddleware`), `PageRequest` paging (`SharedKernel/Paging.cs`), `.Requires(area, action)` markers on every endpoint (`EndpointMetadataTests.cs:15-24`). Not found by Swagger, OpenAPI, Swashbuckle, NSwag, MapOpenApi, ApiVersion, Deprecation, Sunset: there is no OpenAPI document, no written version policy, no deprecation mechanism and no v2 reservation. Those four are NET-NEW here. The endpoints themselves are REUSED; this entry adds no business endpoint except the document route.

Screen: scr-api-docs (shared with RPT-24: version policy summary and link, the OpenAPI document link and download, the coverage list, scopes, keys link, rate limits, error and paging conventions; read-only; `reports.view` or `service_accounts.view` to open; route under the one lazy parent `reports`, child path a proposal). No tier or plan flag hides any API endpoint or this page (no tier gating; a structural test finds no pack or plan check on `/api` routes).

### 1. Versioning policy (written, `docs/api/versioning.md`, NET-NEW)

- `/api/v1` stays the version. Within v1 only ADDITIVE change: a new endpoint, a new optional request field or query parameter, a new response field. Consumers must ignore unknown response fields. A new value of an existing enumeration is announced in the changelog before release (not "additive-safe" for strict clients).
- Breaking change needs `/api/v2`: removing or renaming an endpoint, field or code; changing a type or meaning; tightening validation; changing an error code. One stated exception: an INTEGRITY or SECURITY fix may tighten validation within v1 when it is entered in `docs/api/CHANGELOG.md` marked `integrity` with the release number and shown on scr-api-docs (first use: the mandatory stale-amount and row-version fields on requisition approve, CO-R6-7 item 7); no other exception exists. The prefix `/api/v2` is RESERVED: until used it answers 404 with problem code `version_not_available` and lists the supported versions in header `X-Api-Supported-Versions: v1`.
- Deprecation: an endpoint marked deprecated carries `Deprecation` (RFC 9745 date form) and `Sunset` (RFC 8594 HTTP-date) response headers and a `Link: <.../versioning.md>; rel="deprecation"`, added by one endpoint filter from endpoint metadata `[DeprecatedEndpoint(since, sunset)]`. Minimum notice between `Deprecation` and `Sunset`: 180 days (rule data, orchestrator default, to confirm). After the Sunset date the endpoint answers 410 with code `endpoint_sunset`. Deprecation is announced in the changelog and on scr-api-docs.
- Every response carries `X-Api-Version: v1`. Changes are listed in `docs/api/CHANGELOG.md` (NET-NEW).

### 2. OpenAPI document (D16, D25)

- Generated at build from the minimal API metadata with the first-party `Microsoft.AspNetCore.OpenApi` package (MIT). Adoption rule (docs/licence-register.md: "checked at adoption from the installed package metadata ... and recorded before it is merged"): the Developer reads the `.nuspec` licence expression of the package and of its `Microsoft.OpenApi` dependency (a `microsoft.openapi` folder is present in the local NuGet cache on the build machine; the first-party package itself was not found there by "openapi", so a restore may need the package source) and adds one register row per package; `NoEgressAndNoLicenceTests` stays green (the package makes no network call).
- **Stated fallback (D16):** if the package cannot be added within the no-new-licence rule, a generator in `Wrenchwell.Api` writes OpenAPI 3 JSON from `EndpointDataSource` and endpoint metadata (path, method, area and verb, markers `SignedIn`, `ReturnsSecret`, `RequiresOperationId`, request and response record type names), with body schemas named but not expanded (PARTIAL, listed); the Developer logs a fork. The document, the tests and the screen are identical either way.
- The document is committed as `docs/api/openapi.v1.json`, served by `GET /api/v1/openapi.json` (needs a signed-in session or a key; it holds route and permission metadata and no tenant data and no secret), and a `--check-only` style build step fails when the committed file differs from the generated one (the data-dictionary pattern, `tools/schema-doc/gen.mjs --check-only`). Each operation carries `x-ww-permission` (area.verb), `x-ww-key-allowed` (true only when the verb is a machine verb and the area is not human-only) and `x-ww-idempotency` (X-Client-Operation-Id) extensions, the error problem schema, the paging parameters and the rate-limit headers.

### 3. Coverage and access (RS1)

"Every major record" is open-ended (grounding_B). Defined list, orchestrator default, to confirm: assets, locations, work requests, work orders, PM schedules and cycles, parts, stock transactions, purchase orders, requisitions, vendors, meters and readings, plus the report and KPI reads of RPT-24 and the events pull of PLT-30. **Users are NOT exposed to keys**: grounding_B suggested "users read-only" but `HumanOnlyAreas` holds users, roles, teams, service_accounts, delegations, configuration, organization (`ServiceAccounts.cs:49-50`) and the stricter existing rule stands (RS1). Every endpoint enforces the same tenant, site and role checks as the application. **API keys never hold `view_costs`** (not a machine verb; `AvailableScopesAsync` never offers it, `ServiceAccounts.cs:62-64`): cost fields are ABSENT for keys on every endpoint, never zero. Writes exist only where the app already has the same permission and the verb is a machine verb; no new write endpoint is added here. Key use stays audited (PLT-22, `api_key.*` and `security.api_key_refused`, `ServiceAccounts.cs:24-27`).

### State table (an endpoint's life)

| From | To | Rule |
|---|---|---|
| Current | Deprecated | marked with since and sunset dates; headers on every response; changelog entry |
| Deprecated | Sunset (410) | on or after the Sunset date; code `endpoint_sunset` |
| Current | Replaced in v2 | only under `/api/v2`; v1 keeps working until Sunset |

## SME lens notes

AI persona lenses, not experts; no certification claim. Tags: [V] [SME] [INF] [U].

- Priya Nair [SME]: integrators plan against a written policy; deprecation headers with a notice period let them automate the warning [INF].
- Priya Nair [SME]: the API is the BI path, so a key that can read cost or another tenant is the worst failure; absent cost columns and 404 across tenants are the checks [V Module H PLT-29, RPT-24].
- Walter Fontaine [SME]: key use audited means a record of who read what through the API; unchanged and still required [V Module H].
- Imani Broussard [SME]: the OpenAPI document is generated, not hand-written, so it cannot drift from the code; the check step enforces it [INF].
- Rate limits (per organization and client) are the existing defaults; a per-key limit was not found on disk and is not added (grounding_A 2.4) [V].
- Roles, tenant, cost disclosure: RS; the stricter option is taken (RS1).

## Acceptance

### PLT-29-AC1: The version policy is written and enforced

- **Given** `docs/api/versioning.md` and an endpoint marked `[DeprecatedEndpoint(since 2026-12-01, sunset 2027-06-01)]`
- **When** a client calls it before the Sunset date
- **Then** the response is the normal body with `Deprecation`, `Sunset` and `Link rel="deprecation"` headers and `X-Api-Version: v1`, and after 2027-06-01 the call returns 410 `endpoint_sunset`

### PLT-29-AC2: Notice period and v2 reservation (structural)

- **Given** every endpoint carrying deprecation metadata
- **When** the structural test reads the metadata
- **Then** each Sunset is at least 180 days after its Deprecation date (a seeded negative control with 30 days fails), and `GET /api/v2/anything` returns 404 `version_not_available` with `X-Api-Supported-Versions: v1`

### PLT-29-AC3: The OpenAPI document covers every endpoint

- **Given** the built application
- **When** the structural test lists every mapped route through `EndpointDataSource` and the OpenAPI operations
- **Then** every route appears with its method, `x-ww-permission` and `x-ww-key-allowed`, no route is missing, the committed `docs/api/openapi.v1.json` equals the generated one, and a route added without regenerating fails the check

### PLT-29-AC4: Licence row or the stated fallback

- **Given** the dependency change for the document generator
- **When** the licence tests run
- **Then** either `docs/licence-register.md` holds a row for Microsoft.AspNetCore.OpenApi and for Microsoft.OpenApi with the licence expression read from the installed package and the date, or the hand-written generator is used, no package is added and a Developer fork is logged; in both cases `NoEgressAndNoLicenceTests` passes

### PLT-29-AC5: Keys never see cost (negative)

- **Given** a service account with every machine scope and a human with view_costs
- **When** the key reads a work order, a part, a purchase order and a report with cost fields
- **Then** the cost and price fields are absent in every response (not zero, not null), the same calls by the human show them, creating a key scope `work_orders.view_costs` is refused, and users, roles and configuration endpoints answer 403 for the key

### PLT-29-AC6: Same checks as the app (tenant, site, verb)

- **Given** a key of organization B, a Site A key and a key holding only `work_orders.view`
- **When** they call an organization A work order, a Site B work order and the create endpoint
- **Then** B gets 404, the Site A key gets 404 for the Site B order, the view-only key gets 403 on create, nothing is stored, and the API cross-org test has a failing negative control

### PLT-29-AC7: Rate limit and paging conventions documented and true

- **Given** the documented per-organization and per-client limits and `PageRequest` paging
- **When** a client exceeds the limit and requests page 2 with a page size above the maximum
- **Then** 429 with `Retry-After` is returned as documented, the page size is clamped to the documented maximum, and the document's parameters match the code (a documented parameter that the endpoint ignores fails the check)

### PLT-29-AC8: No tier gating

- **Given** an organization on the lowest plan with no optional pack switched on
- **When** the same key calls every documented endpoint it has scopes for
- **Then** every call is served, no plan or pack check exists on `/api` routes (structural scan), and scr-api-docs is reachable

### PLT-29-AC9: Sibling regression, existing keys and the meter gateway

- **Given** the existing service account "Meter gateway" with scopes meters.create and meters.view
- **When** the filter, headers and document route are added
- **Then** its calls behave as before (a key-like query parameter still 400, CSRF exemption for keys unchanged), no existing endpoint changes its path, shape or code, and an additive field appears without breaking its existing tests

## Out of scope here

Webhook delivery (PLT-30); the report and KPI endpoints (RPT-24); SDK generation; an OAuth flow; per-key rate limits; GraphQL; a developer portal outside the product; a v2 itself.

## Open questions

- The notice period (lean: 180 days) and the "every major record" list need a practitioner's confirmation.
- Whether the OpenAPI document should be public without sign-in for evaluators (lean: no, it needs a session or key).

## Test notes

unit: deprecation header filter, version-not-available problem. structural: route coverage in the document, committed file equals generated, Sunset minimum, no HttpClient, no tier check on `/api`, licence rows. integration: every AC above, cost-absent matrix for keys, cross-org and site negative controls, rate-limit response. docs check: `docs/api/versioning.md` and `CHANGELOG.md` exist. frontend unit: scr-api-docs renders the policy and links.
