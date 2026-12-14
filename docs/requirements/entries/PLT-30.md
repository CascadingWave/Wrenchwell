---
id: PLT-30
title: "Webhooks (subscriptions, signed event outbox, delivery log, pull endpoint; no outbound push)"
module: "Platform (PLT) - Webhooks"
priority: Should
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R4, commits 6baaf00 (backend) and the R4b commit (K323-K334): built and verified red then green (R4 integration, structural, vitest, E2E run6-r4 4/4 with 0 failed requests on 16 page checks; affected chains run6-r1/r2/r3 and Run 5 green). Partial items as written in the change set section 6 and the register (no PDF; webhook push disabled by design (RS6); BI views installed mode only and organization-wide (RS8); sandbox created by the operator only (RS7); people not imported (invitations manual)). Disposition: resolved, integration and E2E verified; owed manual check: the webhook create in a real browser (K334)."
source: "Business_Requirements/cmms-business-requirements-H-platform.md:74 (PLT-30); Runs/Run6/work/grounding_B.md section 3 PLT-30, section 4; grounding_A.md 2.6; Addendum Run 6 D17, D21, D22, D25, RS6, RS9"
parent: "PLT-30 (Module H). Round R4. PARTIAL by ruling RS6: NO outbound HTTP client is added; events are pulled, not pushed."
decisions: ["D17", "D3", "D16", "D21", "D22", "D25", "RS1", "RS6", "RS9"]
owner-overlap: "PLT-29 (the /api/v1 conventions and the OpenAPI document list the events endpoint), PLT-20 and PLT-22 (keys, audit), PLT-10 (isolation: never an event of tenant A to a consumer of B), PLT-56 to PLT-59 (rule actions may emit webhooks only to subscriptions configured here, DR:109), RPT-04 (KPI alert is an event type), PLT-32 (sandbox: events never leave)"
screens: ["scr-wh-subscriptions"]
components: ["WebhookSubscriptionService", "WebhookEventJob (Worker)", "WebhookSigner (HMAC-SHA256)", "GET /api/v1/events", "IWebhookPushWorker (disabled seam)", "rule data webhooks.push_enabled", "NoEgressAndNoLicenceTests (extended)", "ReportingEvents"]
---

# PLT-30 - Webhooks

## Requirement

Source text (Module H, controlling): "**Webhooks** for events (work order created, status changed, meter reading, stock low). **Hardening:** a per-tenant **allow-list of destination hosts**; **SSRF protection** (the server refuses destinations that resolve to loopback, private, link-local or cloud-metadata addresses unless an admin has allow-listed them in installed mode); **payload signing** (each delivery is signed, carries a timestamp, and the receiver can verify and reject replays within an admin-set window); delivery log and retry limit."

**PARTIAL by ruling (RS6, D17).** The product adds NO outbound HTTP client. `NoEgressAndNoLicenceTests` (regex `PhoneHome()`, `backend/tests/Wrenchwell.Tests.Structural/NoEgressAndNoLicenceTests.cs:29`, scan :39-47) forbids `new HttpClient(`, `IHttpClientFactory` and `AddHttpClient` outside `Modules.Identity/Federation.cs` and `Hosting/ConfigRegistration.cs`, and `docs/security/egress.md` lists exactly three destinations ("Nothing else"). Keeping that stands as the conservative option. What is built: the subscription registry, signed events in an append-only outbox, a delivery log, and a PULL endpoint the consumer polls with its own API key (retry is by re-polling). What is NOT built: any push to a consumer URL, the destination allow-list as an enforcement point (nothing connects), and live SSRF protection (nothing connects). The SSRF-safe push worker is a DOCUMENTED DESIGN and a DISABLED SEAM (below), listed for Owner as the decision to allow egress (RS6, Gate 5 package).

Screen: scr-wh-subscriptions (subscription list, create, pause, revoke; secret shown once; event pull log; the push-disabled notice; single-section forms, data-ww-form `wh-subscription`; route under the one lazy parent `reports`, menu "API and webhooks", child path a proposal). Permission (area `reports`, D2): `reports.administer` to create, pause, revoke and rotate; `reports.view` to read the log; the pull endpoint needs a key whose service account holds `reports.view` and the source verb of each event (D3). Phone layout 320 px for the list and log.

REUSE (confirmed paths): service accounts, keys and scopes (`Modules.Identity/ServiceAccounts.cs`); key middleware (`Api/Infrastructure/Pipeline.cs:159-205`); Worker job loop (`Hosting/OrganizationJobs.cs:31-60`); the retry and dead-letter pattern of `Modules.Notifications/OutboxDelivery.cs:116-123` (as a design reference only); Data Protection for stored secrets (`docs/security/encryption-and-secrets.md`); audit chain as the event source (`audit.audit_event`, event constants such as `WorkOrderEvents.Closed = "workorders.workorder.closed"`, `Work.Contracts/WorkOrderStateTable.cs:144`, and `RequestEvents.Submitted = "requests.request.submitted"`, `Work.Contracts/RequestStateTable.cs:66`); `PrivateNetworkPolicy` (`Modules.Identity/Federation.cs:622-660`) for the documented push design only. NET-NEW: `webhook_subscription`, `webhook_event`, `webhook_delivery_log` (M072), `WebhookEventJob`, the pull endpoint, the signer, the screen, the disabled seam and its rule data. Grounded by search: webhook, callback, subscriber, "event subscription": none on disk.

### Event types and payload (D17; spec-accuracy note below)

Built types: `workorder.closed`, `request.created`, `pm.overdue`, `kpi.alert`. Sources: `workorders.workorder.closed` audit events; `request.created` is mapped to `requests.request.submitted` (no `.created` constant was found by that search; the Developer confirms the mapping); `pm.overdue` is derived once per (PM instance, due date) from past-due `pm_instance` rows (the audit chain holds no overdue event; the existing reminder item types are `pm_instance`/`pm_cycle`, `Run4PmGeneration.cs:126`); `kpi.alert` from a fired `kpi_alert_rule` (RPT-04). The payload is THIN: event id, type, organization id, site id, subject type and id, occurred_at; no cost, no free text, no personal data, no secrets. The consumer fetches the record through the API (PLT-29), which re-checks access. A cost field can never appear in an event.

Fan-out: `WebhookEventJob` (Worker, per org, advisory lock, idempotent by unique (subscription, source key)) reads new audit events after its cursor, and for each Active subscription writes one `webhook_event` row only if the subscription's service account holds the source-area view verb at the event's site (D3, necessary not sufficient). The row carries a per-subscription monotonic `seq`, the payload, a timestamp and the signature.

Signature: header value `t=<unix timestamp>,v1=<hex HMAC-SHA256(secret, t + "." + body)>` stored on the event and returned with it; the consumer verifies and rejects an event older than the replay window (admin-set; default 5 minutes, orchestrator default from grounding_B, to confirm; a pull consumer may poll later, so the window is applied by the consumer against `t`, and events carry their own id for dedupe). The per-subscription secret is generated once, shown once, stored encrypted with Data Protection (never hashed: HMAC needs it), rotated by creating a new secret (old one revoked), and never appears in the log, the audit payload or an event.

### Pull endpoint

`GET /api/v1/events?after=<seq>&limit=<n>` (`.Requires(Areas.Reports, Actions.View)`, key calls only; default and maximum `limit` from rule data) returns the events of the caller's own subscription(s) with `seq > after`, oldest first, each with payload and signature, plus `nextAfter` and `hasMore`. Retry-by-poll: events stay readable for the retention period; re-requesting the same `after` returns the same events. Access is re-evaluated at pull: an event whose site the account can no longer see is withheld (and counted in the log). Another subscription's or tenant's events are never returned (404 style: an empty page, never a hint). `webhook_delivery_log` records each pull (key id, range, count, status `served`), append-only; an event never shows "delivered", only `pending` or `served` (n pulls).

### Disabled push seam (documented design, structural test)

Interface `IWebhookPushWorker` with the only registered implementation `DisabledWebhookPushWorker` (does nothing, logs once at startup "push disabled"). Rule data `webhooks.push_enabled` (default false, platform-only rule set; not overridable by an organization). The design document `docs/security/webhooks-push-design.md` (NET-NEW) states: destination host allow-list per tenant; resolve-and-check at connect time with `PrivateNetworkPolicy` (hosted mode forbids private, loopback, link-local, cloud-metadata; installed mode may allow private by admin setting); no redirects; retry limit 5 with backoff (orchestrator default, to confirm); the same signature as above; and the required `egress.md` and allow-list entries. The structural test proves: no `HttpClient`, `IHttpClientFactory` or `AddHttpClient` in any Reporting or webhook file, the only worker implementation is the disabled one, `webhooks.push_enabled` is false in the seed, and the existing regex scan still passes with no new allow-list entry. Enabling push needs a decision by Owner and a new entry in `egress.md`; it is not part of Run 6.

### State table (subscription)

| From | To | Who | Event |
|---|---|---|---|
| (new) | Active | `reports.administer`; the service account must exist and be active | `reporting.webhook.subscribed` |
| Active | Paused | administrator; no new events are written while paused | none in D21; the change is audited with the subscription's field change (recommend the orchestrator add `reporting.webhook.paused` and `.resumed` to D21) |
| Paused | Active | administrator | as above |
| Active or Paused | Revoked | administrator, reason; the secret is destroyed; existing events remain readable until purge | `reporting.webhook.revoked` |

Retention (D21, RS9): `webhook_event` purgeable after 90 days; `webhook_delivery_log` 400 days; subscriptions retained (revoke only); no DELETE grant on any of the three tables; events and log are also without UPDATE.

Sandbox (PLT-32): events in a sandbox organization are written but never served outside the sandbox (keys are rejected across kinds).

## SME lens notes

AI persona lenses, not experts; no certification claim. Tags: [V] [SME] [INF] [U].

- Priya Nair [SME]: a push endpoint is an SSRF and exfiltration surface; shipping a pull endpoint with signed events and an honest "push disabled, needs your decision" is the defensible default [V Module H PLT-30 hardening text].
- Priya Nair [SME]: thin events plus fetch-through-API keeps cost and personal data out of the event stream by construction [INF].
- Walter Fontaine [SME]: the delivery log is evidence of what a consumer pulled and when; keep key id, range and count, not the payload [INF].
- Imani Broussard [SME]: the HMAC secret is stored encrypted and shown once; a leaked log must never allow forging an event [INF].
- Raymond Guidry [SME]: KPI alerts as events let a BI team react to a threshold; they carry the KPI code and period only [INF].
- Roles, tenant, retention, egress: RS; the stricter option is taken (RS1, RS6, RS9).

## Acceptance

### PLT-30-AC1: Create a subscription, secret shown once

- **Given** an administrator with reports.administer and an active service account "BI feed" holding work_orders.view
- **When** the administrator creates a subscription for `workorder.closed` with an optional target URL `https://bi.example.test/hook`
- **Then** the subscription is Active, the secret is shown once and never again, `reporting.webhook.subscribed` is audited without the secret, the URL is stored only for the consumer's tooling and is never contacted, and an account without work_orders.view is refused at save with 422 `account_lacks_source_access`

### PLT-30-AC2: An event is written, thin and signed

- **Given** the subscription above and a work order at Site A closed by a user
- **When** `WebhookEventJob` runs
- **Then** one `webhook_event` exists with seq 1, a payload holding only event id, type, org, site, subject and occurred_at, a signature `t=...,v1=...` that verifies with the secret, and no cost, free text or personal field

### PLT-30-AC3: Pull with retry-by-poll

- **Given** 3 events and the "BI feed" key
- **When** the key calls `GET /api/v1/events?after=0&limit=2`, then `after=2`, then `after=0` again
- **Then** the pages hold events 1-2 and 3, `nextAfter` and `hasMore` are correct, the repeat of `after=0` returns the same two events (retry by poll), and three `webhook_delivery_log` rows record key id, range, count and status `served` with no payload

### PLT-30-AC4: Subscriber access is re-evaluated (negative)

- **Given** the "BI feed" account limited to Site A and a work order closed at Site B, then a Site A event after the account loses work_orders.view
- **When** the job runs and the key pulls
- **Then** no event is written for the Site B order, the Site A event written earlier is withheld at pull after the verb is removed and counted in the log, and nothing about Site B is revealed

### PLT-30-AC5: Tenant and subscription isolation (negative)

- **Given** a key of organization B and a second subscription of organization A for another account
- **When** each calls the events endpoint
- **Then** B gets an empty page or 401 with no event of A, the second subscription never sees the first one's events, a user without reports.view gets 403 on the log screen, and the isolation class for the three tables has NC1_ and NC2_ methods with a failing negative control

### PLT-30-AC6: Revoke, pause and append-only (negative)

- **Given** an Active subscription with events
- **When** the administrator pauses it, resumes it, revokes it, and a client attempts UPDATE or DELETE of an event or log row as `ww_app`
- **Then** a paused subscription writes no new events, revoke destroys the secret and audits `reporting.webhook.revoked` with the reason, pulls by the revoked subscription's key return no events, and the UPDATE and DELETE are refused at the database (no grant)

### PLT-30-AC7: No outbound HTTP client (structural)

- **Given** the source of the Reporting module, the webhook files and the Worker
- **When** the structural test scans them and the existing `NoEgressAndNoLicenceTests` run
- **Then** no `HttpClient`, `IHttpClientFactory`, `AddHttpClient` or absolute-URL call is present, no allow-list entry was added, the only `IWebhookPushWorker` implementation is `DisabledWebhookPushWorker`, rule data `webhooks.push_enabled` is false, and a seeded probe file containing `new HttpClient(` makes the scan fail

### PLT-30-AC8: Retention purge of events

- **Given** a webhook event aged 91 days, one aged 30 days and a delivery log row aged 100 days
- **When** the retention run executes
- **Then** the 91-day event is purged, the 30-day event and the 100-day log row stay, subscriptions are untouched, and the purge is audited by the retention module

### PLT-30-AC9: Sibling regression, the egress documents and Run 4 rules

- **Given** `docs/security/egress.md`, the Run 4 automation actions and the notification outbox
- **When** webhooks are added
- **Then** `egress.md` still lists exactly the three destinations, rule actions do not emit to any URL (a rule action referencing a subscription only creates a `webhook_event`, DR:109), and the notification outbox and mail delivery behave as before

## Out of scope here

Any outbound push, destination allow-list enforcement, live SSRF protection and push retry (the design is written, the seam disabled); the BR event examples "meter reading" and "stock low" and "status changed" (see the note); Zapier or other connector marketplaces; replay UI beyond re-polling.

## Open questions

- The decision to allow egress for a push worker (Owner); the retry limit and replay window values.
- Whether `request.created` should map to `requests.request.submitted` or to a new created event.

## Spec-accuracy note (not silently deviating)

The BR examples are work order created, status changed, meter reading, stock low; D17 names work order closed, request created, PM overdue, KPI alert. D17 is followed. The BR examples are the same mechanism (one registry entry and one source mapping each) and can be added without a design change; recommend the orchestrator add `workorder.created` and `workorder.status_changed` to D17 before build.

## Test notes

unit: signature construction and verification, replay-window helper, seq monotonicity. structural: no HttpClient anywhere in the new code, disabled worker only, `webhooks.push_enabled` false, event names registered, no DELETE or UPDATE grant, migration lock entry. integration: every AC above, parallel job runs (idempotent fan-out), cursor semantics, site re-evaluation, cross-org negative control. frontend unit: secret-shown-once panel and the push-disabled notice. e2e: create, pull with a key, revoke, at 320 px.
