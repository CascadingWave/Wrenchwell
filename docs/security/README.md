# Wrenchwell - Security documentation pack

Build version: <filled by release step> / Date: <filled by release step>

**Requirement:** PLT-07 (security documentation pack: data flows, ports, encryption, dependency list, supported
environments). **Audience:** the licensee's IT and security staff who install and run Wrenchwell.

## Scope

This pack describes what the Wrenchwell code in this build actually does to protect data: how it is deployed, how
organizations are kept apart, how people sign in, what is encrypted, what is logged, what leaves the installation, and
how dependencies are checked. Every control names the file in the source tree (paths are relative to the repository
root) or the architecture section it comes from. Where a control is designed but not built in this slice (S1), the
pack says "not implemented in S1"; where it was not checked, it says "not verified".

This pack makes **no certification claim and no regulatory sign-off statement**. It describes installed software
that the licensee runs on its own infrastructure; controls of that infrastructure (hosts, network, disks, backups,
certificates) are the licensee's.

Decision references (D03, D74 and so on) point to the Run 1 decision log kept with the product's build records. Run 2
references (D1 to D13 with the item id, for example "Run 2 C-01, decision D1", and forks R2-nn) point to
`docs/requirements/run2-decision-register.md`. Run 3 references (forks F1 to F131, rulings R-n, spec-accuracy findings
SF-n) point to `docs/requirements/run3-decision-register.md` and `docs/prebuild/Wrenchwell_Run3_Rulings_Register_v1.md`. Run 4 references (forks K1 to K153, decisions D1 to D27, amendments A1 to A8) point to
`docs/requirements/run4-decision-register.md` and `docs/architecture/Wrenchwell_Run4_Architecture_Addendum_v1.md`. Run 5 references (forks K186 to K240) point to `docs/requirements/run5-decision-register.md`. Run 6 references (forks K272 to K334, decisions D1 to D28, amendments A1 to A13, rulings RS1 to RS12) point to
`docs/requirements/run6-decision-register.md` and `docs/architecture/Wrenchwell_Run6_Architecture_Addendum_v1.md`.

## Contents

| File | Topic |
|---|---|
| [overview.md](overview.md) | Components, data flows, ports, supported environments |
| [tenancy-and-isolation.md](tenancy-and-isolation.md) | How one organization's data is kept from another's |
| [authentication-and-mfa.md](authentication-and-mfa.md) | Passwords, multi-factor sign-in, passkeys, sessions, CSRF, single sign-on (OIDC and SAML), badges, request rate limits, link tokens |
| [authorization.md](authorization.md) | Permissions, site scope, the operator console boundary, qualification evidence, custody |
| [audit-chain.md](audit-chain.md) | Append-only, hash-chained audit trail |
| [retention-and-legal-hold.md](retention-and-legal-hold.md) | Retention periods, delete guard, legal hold, purge |
| [encryption-and-secrets.md](encryption-and-secrets.md) | TLS, encryption of stored secrets, hashing, secret files |
| [egress.md](egress.md) | Outbound connections (what the product connects to) |
| [logging-and-pii.md](logging-and-pii.md) | What is logged and what is kept out of logs |
| [vulnerability-management.md](vulnerability-management.md) | Dependency scanning, licence register, release gate |
| [responsible-disclosure.md](responsible-disclosure.md) | How to report a security problem |
| [threat-model.md](threat-model.md) | Summary of threats, controls and evidence |
| [run3-threat-model.md](run3-threat-model.md) | Run 3: STRIDE per surface (requests, work orders, comments, closeout), residual risks, RS list |
| [run3-public-intake.md](run3-public-intake.md) | Run 3: public request links, bot controls, confirm by email, anonymous uploads, status page, spam |
| [run3-comments-and-notifications.md](run3-comments-and-notifications.md) | Run 3: comment visibility, mentions, notices, moderation |
| [run3-closeout-and-sealed-records.md](run3-closeout-and-sealed-records.md) | Run 3: separation of duties, seal, addenda, reopen window, legal hold check, out of service |
| [run3-exports.md](run3-exports.md) | Run 3: CSV exports and formula neutralisation (R7a) |
| [run4-threat-model.md](run4-threat-model.md) | Run 4: automation rule engine (loops, rate caps, kill switch, regulated deny list, no egress, dry run), the system actor, PM import and export, reminder digests |
| [run5-threat-model.md](run5-threat-model.md) | Run 5: stock quantity integrity and concurrency, cost and price disclosure, PO approval and duty separation, vendor contact data, receiving tolerance, tenant isolation of the new tables, CSV formula injection, reorder drafts, scan codes, retention, Worker jobs |
| [run6-threat-model.md](run6-threat-model.md) | Run 6: report access and cost disclosure, streamed exports and packets, scheduled delivery to recipients, API versioning and keys, webhooks and the signed pull feed, BI read-only views, sandboxes, tenant isolation of the new tables, audit and retention, owed manual checks |
| [run7-findings.md](run7-findings.md) | Run 7: every security finding of the run with its state after fix round 3 (fixed, with the change; or carried, with the reason and the suggested fix) |
| [webhook-push-design.md](webhook-push-design.md) | Run 6: webhook push delivery, design only and a disabled seam (no outbound HTTP) |
| [../audit/event-catalog.md](../audit/event-catalog.md) | Audit event catalog (Run 3 work events, Run 5 inventory and purchasing events, Run 6 reporting events) |

## Dependency list

The dependency list for a build is the scanned dependency report of that same build (PLT-07 AC1, PLT-25), produced
by the release step, together with the licence register `docs/licence-register.md` and the library currency record
`docs/library-currency.md`. See [vulnerability-management.md](vulnerability-management.md).

## Keeping this pack true

- The release checklist stamps the version and date line above and fails the build if the pack is missing (PLT-07 AC2).
- When a port, outbound flow, encryption statement or dependency changes, the matching file here changes in the same
  change set.
