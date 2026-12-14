# Webhook push delivery: design and disabled seam (PLT-30, Run 6 R4a)

Status: **not built, by decision.** Wrenchwell makes no outbound HTTP call (RS6, Addendum D17, `docs/security/egress.md`,
`NoEgressAndNoLicenceTests`). Webhook events are written to a signed outbox (`app.webhook_event`) and **pulled** by the
subscriber's own service account through `GET /api/v1/events?after=`. Allowing a push worker is an egress decision listed for Owner.

## What exists now

- `IWebhookPushDispatcher` (Wrenchwell.Modules.Reporting.Contracts) is the seam a push worker would use.
- Its only implementation is `DisabledWebhookPushDispatcher` (Wrenchwell.Modules.Reporting): `Available` is false and every dispatch
  answers `Unavailable`; it sends nothing. A structural test (`Run6RoundR4Tests.PLT30_AC7_*`) fails the build if a second
  implementation appears, and another fails it if the Reporting module gains an outbound client.
- Rule data `webhooks.push_enabled` is `false` in `system-seed.json`. Even if an organization set it to true, the disabled
  dispatcher would still send nothing; the Webhooks and events screen says "Events are available to pull; sending to your URL
  is not enabled" (corrected 2026-11-10 to the built copy in `frontend/src/app/features/reports/reports-strings-r4.ts`).
- `webhook_subscription.target_url` is optional, https only, refused for a literal private, loopback or link-local address and for
  localhost, stored for the consumer's own tooling, and never called.

## The pull feed (built)

- Events: `workorder.created`, `workorder.status_changed`, `workorder.closed`, `request.created` (from `requests.request.submitted`),
  `pm.overdue`, `kpi.alert` (A9). Payloads are thin: ids, type, site, subject kind, id and number, status or transition, times.
  Never cost, price, names, titles or free text (a cost KPI alert carries only `breached: true`).
- Signature: `v1 = hex(HMAC-SHA256(key = UTF-8 bytes of the secret, message = "<t>.<payloadSha256>.<seq>"))`, signed at serve time
  with a fresh `t` (unix seconds) and `kv` = the secret version; `payloadSha256` is the hex SHA-256 of the canonical payload (UTF-8
  JSON, keys sorted, no whitespace). A consumer rejects a `t` older than the subscription's replay window (default 300 s) and compares
  in constant time.
- The secret (`whsec_` + base32 of 32 random bytes) is shown once (create, rotate) and stored only as ASP.NET Core Data Protection
  ciphertext (HMAC needs the secret; it is never hashed, logged or audited). Revoke destroys it.
- Paging by `seq` per subscription; a repeat of the same `after` answers the same events (retry by poll); `after` and
  `POST /events/ack` acknowledge forward only. Each serve is logged `served` by seq in `app.webhook_delivery_log` (no payload, no
  address, no URL). A paused subscription writes and serves nothing (no backfill on resume); a revoked one answers 409.

## If push is allowed later (the design to build then)

1. A Worker job claims open events per active subscription with `target_url`, oldest seq first, at most `retry_limit` attempts with
   exponential backoff; a dead event is flagged once (`reporting.webhook.event_dead`) and can be requeued by an administrator.
2. The HTTP client is created only by the push worker, with the primary handler of `PrivateNetworkPolicy` (to be lifted to
   SharedKernel as `NetworkAddressPolicy`): the resolved address is checked after DNS resolution and on every redirect (redirects
   off), private, loopback, link-local, CGNAT and metadata ranges are refused, TLS 1.2+ only, a 10 s timeout, a 64 KB response cap.
3. Headers: `X-Wrenchwell-Signature: t=<unix>, v1=<hex>, kv=<version>`, `X-Wrenchwell-Event-Id`, `X-Wrenchwell-Seq`; the body is the
   canonical payload. A 2xx acknowledges; anything else is retried.
4. A sandbox organization never pushes (`suppressed_sandbox`); an organization whose `push_enabled` is false logs
   `suppressed_push_unavailable` once per subscription per day.
5. `egress.md` gains the push worker as the second allowed outbound path, and `NoEgressAndNoLicenceTests` gains its file.
