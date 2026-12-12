# Wrenchwell API versioning policy (PLT-29)

Run 6 R4a. Applies to every route under `/api/v1`. The API is documented by the OpenAPI 3 document `GET /api/v1/openapi.json`
(committed as `docs/api/openapi.v1.json`; see section 5). Changes are listed in [CHANGELOG.md](CHANGELOG.md).

## 1. One version: v1

- `/api/v1` is the version. Every answer under `/api/v1` (success, refusal or error) carries the header `X-Api-Version: v1`.
- Consumers must ignore response fields they do not know.

## 2. What may change within v1 (additive only)

Allowed without a new version:

- a new endpoint;
- a new optional request field or query parameter;
- a new response field.

A new value of an existing enumeration (a state, a reason code, an event type) is announced in the changelog before the
release that ships it: strict clients may not treat it as safe.

Breaking changes need `/api/v2`: removing or renaming an endpoint, a field or an error code; changing a type or a meaning;
tightening validation; changing an error code.

**The one exception (integrity or security).** An integrity or security fix may tighten validation within v1 when it is
entered in [CHANGELOG.md](CHANGELOG.md) marked `integrity` with the release number and shown on the API reference page
(scr-api-docs). No other exception exists. First use: requisition approve requires `rowVersion` and `amountUsd`
(CO-R6-7 item 7, Run 6).

## 3. Deprecation and sunset

- An endpoint is deprecated by endpoint metadata (`DeprecatedEndpoint(since, sunset)`, set with `.Deprecated(...)` on the route).
  One endpoint filter adds to every answer of a deprecated endpoint:
  - `Deprecation: @<unix seconds>` (RFC 9745) - the date it was deprecated;
  - `Sunset: <HTTP-date>` (RFC 8594) - the date it stops working;
  - `Link: <docs/api/versioning.md>; rel="deprecation"; type="text/markdown"` - this policy.
- **Minimum notice: 180 days** between `Deprecation` and `Sunset` (orchestrator default, to confirm with a practitioner). The
  application refuses to start with a shorter notice and a structural test checks every deprecated endpoint.
- On and after the Sunset date the endpoint answers **410** with problem code `endpoint_sunset` (the 410 still carries `Sunset`
  and `Link`, not `Deprecation`).
- Every deprecation is announced in the changelog and on scr-api-docs.

| From | To | Rule |
|---|---|---|
| Current | Deprecated | marked with since and sunset dates; headers on every answer; changelog entry |
| Deprecated | Sunset (410) | on or after the Sunset date; code `endpoint_sunset` |
| Current | Replaced in v2 | only under `/api/v2`; v1 keeps working until its Sunset |

Note: the Run 2 C-16 path-token routes (`GET`/`POST /api/v1/auth/invitations/{token}` and `/api/v1/auth/password-reset/{token}`)
are the first deprecated endpoints (since 2026-11-01, sunset 2027-05-01). They keep their Run 2 `Deprecation: true` value,
which existing clients and tests read; they carry `Sunset` and `Link` like every other deprecated endpoint.

## 4. Reserved prefixes

`/api/v2` is **reserved**. Until it is used, any `/api/v2/...` (and any other `/api/vN/...`) answers **404** with problem code
`version_not_available` and the header `X-Api-Supported-Versions: v1`, signed in or not.

## 5. The OpenAPI document

- Generated from the minimal API metadata by the first-party package `Microsoft.AspNetCore.OpenApi` (MIT; licence register row).
  It cannot drift from the code: the document is built from the mapped routes.
- `GET /api/v1/openapi.json` needs a signed-in session or an API key (`X-Api-Key`); it holds route and permission metadata, no
  tenant data and no secret. Operator routes are not documented.
- Each operation carries `x-ww-permission` (the permission the route checks, `area.verb`; an any-of rule reads
  `work_orders.execute or work_orders.edit`), `x-ww-key-allowed` (true only when the verb is a machine verb - view, create,
  edit, export - and the area is not human-only) and `x-ww-idempotency` when the route requires `X-Client-Operation-Id`. A
  deprecated operation is marked `deprecated: true` and carries `x-ww-sunset` (the sunset date, `yyyy-MM-dd`).
- The committed copy `docs/api/openapi.v1.json` is regenerated and checked by the build step (the data-dictionary pattern):

  ```text
  dotnet run --project backend/src/Wrenchwell.Api --no-build -- --openapi-out <repo>/docs/api/openapi.v1.json
  dotnet run --project backend/src/Wrenchwell.Api --no-build -- --openapi-check <repo>/docs/api/openapi.v1.json
  ```

  Give an absolute path (`dotnet run` starts in the project folder). The run environment (`scripts/dev/ww-env.ps1`) must be
  loaded because the host is built; it is not started, no port is opened and the database is not contacted.

  The check exits 1 when a route was added or changed without regenerating the file.

## 6. Access (unchanged rules, stated here)

- Every endpoint applies the same tenant, site and role checks for a key as for a person.
- **API keys never hold `view_costs`**: cost and price fields are ABSENT for keys (never zero, never null), and a cost KPI is
  listed `available: false` with the reason "not available to API keys".
- Users, roles, teams, service accounts, delegations, configuration and organization settings are human-only: a key gets 403.
- Rate limits are per organization and per client (429 with `Retry-After`). Paging uses `page` and `pageSize`; the page size is
  clamped to the documented maximum.
- No plan, tier or pack check exists on `/api` routes.
