# Wrenchwell 1.0: release notes (summary)

**Status:** written in Run 17 round R5 (2026-12-07); completed at Gate 4/5 (2026-12-08) on the final head 29e1e0af, which passed the full regression of record and the E2E chain.
**Base:** main a0c78fe7 (Runs 1 to 9, 12, 13, 13b, 14, 15 and 16 merged). Run 17 is on branch feature/20261206-wrenchwell-run17, not yet merged.
**Run 17 added no new features.** It hardened tests, fixed carried findings, finished the mobile work, and ran the security review.

This page is a summary. Each section points to the detail. The status of each requirement lives only in `docs/requirements`. This page does not restate it.

Standing rules: English only. Every amount is in USD. No PDF output. No outbound push. No accessibility conformance is claimed. No legal, compliance or practitioner sign-off is claimed.

## 1. What is in 1.0

Detail: `docs/release/ReleaseNotes_1.0_core.md` (Part 1 and the appendix of every Resolved or Closed entry).

| Module | Summary |
|---|---|
| Requests | Staff and public requests, abuse limits, triage, merge, safety concerns, conversion to work orders. |
| Work orders | Types, statuses, safety flags and permits, assignment, multi-asset orders, checklists, time, cost in USD, downtime, parts, signatures, closeout, addenda, reopen, projects, print and CSV. |
| Scheduling and PMs | Calendar, meter and event triggers, regulated hard limits, generation ahead of time, change control, schedule board, frozen week, backlog, deadline clocks. |
| Assets and locations | Location and asset trees, naming rules, import, criticality, status history, transfers, documents, warranties, meters, labels and QR, custody. |
| Inventory and purchasing | Parts master, storerooms and bins, an append-only stock ledger, reservations, reorder points, vendors, requisitions, purchase orders, receipts, cycle counts, calibration. |
| Reporting | Report catalogue and builder, schedules, KPI alerts, versioned KPI definitions with two-person approval, compliance reports, audit packets, dashboards, queued exports. |
| Platform and API | Installed and hosted editions, database-level org isolation, MFA, SSO (OIDC and SAML), passkeys, roles per action and site, append-only audit, retention and legal holds, versioned REST API, pulled webhook events, badge sign-in, automation rules. |
| Onboarding | Import wizard, people import as invitations, starter asset classes, labels, first-steps card. |
| Mobile technician app (Run 8, finished in Run 17) | Offline work, sync with conflicts, encrypted store, offline signatures with identity check, device registry and remote wipe, workstation mode, badge sign-in. See section 6. |
| Module K pack hooks (Run 9) | Calculations, deadline clocks, pack records, attributes, signatures, qualifications, permits, documents, holds, checklists. |
| Safety pack (Run 12), Fleet pack (Run 13), Healthcare facilities pack (Run 13b) | Structure only. No standards text. Owed human checks per pack. Detail in the core notes. |
| HVAC and refrigerant pack (Run 14) | `docs/release/Wrenchwell_Run14_Release_Pack_C_v1.md` |
| Regulated electronic records and Food (Run 15) | `docs/release/Run15_ReleaseNotes.md` |
| FIFO inventory costing and vendor invoices (Run 16) | `docs/release/Run16_ReleaseNotes.md` |

Scope note: Part 2 of the core notes was written in Run 7. It lists the Healthcare, HVAC, Food and Regulated records packs and FIFO costing as release 1.1. Those were later built and merged (Runs 13b to 16). Ruling 2026-12-12 (Scott): all built packs and FIFO costing are part of 1.0 (the owed checks in section 7 still apply). They are built, merged and covered by the full regression of record.

### What Run 17 changed

- **Test reliability (FX17-1 to FX17-9).** One regression driver (g17reg.ps1) with a dry run and a 5-second FAIL rule. The E2E one-time-code wait is gone (stored signed-in state; no product change). Root cause of the Run 9 fixture failures (F1731: the assets list ignores `q=`). Order effects fixed at the root after two seeded shuffled runs.
- **Carried Run 16 findings (FX17-10 to FX17-20).** FIFO count variance threshold, uncovered quantity on reversal, FIFO cost visibility for one-site holders, transit-loss cost, the stock value KPI text for existing organizations, cut-over consumptions, shortfall price, shipping-row lookup, team-join warnings and training privacy, the stock settings card, and a guard-preserving audit repartition command.
- **Mobile (FX17-21 to FX17-29).** Server address per adopter build, push statement, real-server contract check, dependency update, regenerated API types, licence pointer, adopter checklist.
- **Security review (R4).** Fixes for S17-1 to S17-4, S17-8, S17-10 to S17-14, S17-16, S17-18 to S17-20 in commit 10fba22a. See section 4.
- **Product defect F1934 (R4).** The report schedule, KPI alert and executive summary forms now search every person for recipients. Before, only the first 50 names could be chosen.

## 2. Not in 1.0 (the 1.1 list)

| Item | Why | Source |
|---|---|---|
| MOB-13 voice to text (Should) | No new features in Run 17 (F1913, FX17-29). | run17-decision-register.md |
| MOB-16 location (Should) | No new features in Run 17 (F1913, FX17-29). | run17-decision-register.md |
| MR8-30 to MR8-33 | Run 8 mobile slice, deferred (reason in each entry). MR8-31 is store submission. | core notes appendix |
| Webhook push, KPI alerts by SMS or webhook | The product makes no outbound calls. | core notes Part 2 |
| PDF output of work orders, purchase orders, reports, packets and the executive summary | No PDF engine. | core notes Part 2 |
| A real malware scanner | Depends on the licensee's choice. | core notes Part 2 |
| Sandbox created by the organization itself, BI connectors, a chart library | Release 1.1 backlog. | core notes Part 2 |
| AI features | Moved out of 1.0 by the scope decision. | core notes Part 2 |
| Cloud install kit for Azure and AWS | Planned for Run 18. | core notes Part 2 |
| REC-23, REC-42, REC-55, REC-56, FDA-12, FDA-20, FDA-22, FDA-37, FDA-38, FDA-43, FDA-44, FDA-45, FDA-58, part of FDA-50 | Deferred by Run 15 addendum PD30. | known-issues.md |
| REC-54, REC-58, FDA-19, FDA-23, FDA-29, FDA-30 | Round R9 not built (F1714); candidates for 1.1.x. | known-issues.md |
| Restoring one organization in place, and a maintenance mode | Core notes assign these to Run 17. Run 17 built no new features, so they are not in 1.0. | core notes Part 2 |
| The Expo and jest major upgrade | Needed to clear the minimatch and glob moderates. | known-issues.md |

The full deferred tables, with every Run 5 to Run 7 item, are in Part 2 of the core notes.

## 3. Known issues

Detail: `docs/release/known-issues.md`.

- F1691: a number-step reading unit cannot be corrected by revision.
- F1622: the work-order readable form of signatures is deferred.
- F1704: the audit partition job skips a month already in the default partition. Run 17 adds a guard-preserving operator command that attaches those rows unchanged as their month's partition (FX17-20, with the Gate 4 audit record G4-2).
- A wrong current password on a password change counts toward the account lockout (S17-8, by design). A person holding a signed-in session can therefore lock the account's owner out by guessing. This is the conservative choice: the lockout protects the credential. Listed as a ruling for the Orchestrator (RS identity).
- Mobile build-time advisories: 22 moderate (minimatch and glob), none high or critical. Build and test tooling only.
- The repository root LICENSE is owed (F1924).
- Run 16 E2E first-run failures: Run 17 R1 traced and fixed these. Final proof: E2E chain alone on fresh databases at the final head 29e1e0af (2026-12-08 04:19 to 05:14): desktop 263 passed, 1 skipped, 0 failed (28 min); phone 48/48 (3.4 min); demo 54/54 (21 min).
- Test tooling carried (no product effect): the regression driver marks steps under 5 s FAIL even when their tests passed; the frontend unit test prj-r8 PRJ_LIST is load-sensitive (fix: await the router navigation in the spec); the smoke-headers skip is broader than the GET plus ERR_ABORTED rule; answeredOk covers every GET resource type; the E2E fetch drain uses private Playwright internals (F1951).
- Security items carried from Run 17 R4 (F1940): S17-5, S17-6, S17-9, S17-15, S17-17, badge limiter key sweep (S17-22 was fixed at Gate 4, G4-5). Also carried, Low: background job logs keep the exception type only, the S17-19 intent of never logging personal data. See `security-review-1.0.md` section 4.

## 4. Supply chain and security posture

Detail: `docs/release/security-review-1.0.md`.

- Whole-product review in ten areas. No Critical, no High, no cross-org path. 341 tables with ENABLE and FORCE RLS. 1381 routes with an access marker.
- 22 findings (S17-1 to S17-22). 14 fixed in commit 10fba22a, S17-7 fixed in the R2 fix round, S17-21 fixed in R4 (licence register rows), S17-22 fixed at Gate 4; 5 carried with reasons. The Gate 4 Compliance/Security Engineer pass found G4-1 to G4-6, and the Stage 7 headers check found H1 and H2. All were fixed except G4-6, where the operator text was changed and the lock kept (security-review-1.0.md section 4a).
- Two carried findings are Medium and Confirmed and are domain-amplified by the reviewer: S17-5 (legal hold scope) and S17-6 (audit time from the host clock). Tiering is the Orchestrator's at Gate 4.
- Scans: backend 68 projects, 0 vulnerable. Frontend 0. Mobile `npm audit --omit=dev` 20 moderate, 0 high, 0 critical.
- The release gate now audits mobile/ too (S17-2).
- No active accepted-risk line in `scripts/ops/vuln-exceptions.txt`.
- SonarQube: not available; accepted by the Orchestrator.
- Mobile dependency licences updated in Run 17 (FX17-25): cross-spawn 7.1.2 (MIT), ws 7.5.14 and 8.23.1 (MIT), node-forge 1.4.4 (BSD-3-Clause OR GPL-2.0), terser 5.51.4 (BSD-2-Clause). The licence register is `docs/licence-register.md`.

## 5. Performance

Measured in Run 17 R4 on a generated organization: 5,000 assets, 25,000 parts and 2,000 work orders. All 11 API calls are within budget; the slowest is the live stock value KPI at p95 248 ms, against 1,000 ms. All 10 main screens are ready within p95 742 ms, against 2,500 to 3,000 ms. The initial web bundle is 580.21 kB, against 600 kB. These are single-user numbers on one machine with a Debug API; no load test was run. Budgets, numbers and how to repeat them: docs/release/performance-budgets.md.

The budgets go in `docs/release/performance-budgets.md`. That file does not exist yet. The R4 performance scripts are committed (52825e34: calls-r17.json, pageload-r17.mjs). The earlier baseline runbook is `docs/runbooks/performance-baseline.md`.

## 6. Mobile statement

- The mobile app was built and tested on simulators, on the web target, and with the jest suite.
- jest: 173 suites, 960 passed, 8 pending. tsc exit 0. gen-api check green. Real-server contract test 9/9.
- **Real-device testing is OUT OF SCOPE for 1.0.** No test ran on a real phone.
- **App store publishing is OUT OF SCOPE for 1.0.** Nothing is submitted to a store.
- The app id stays `com.wrenchwell.technician.dev`. Each adopter sets its own id, name, icon and server address when it builds the app (`docs/install/mobile-build.md`).
- A release build without a server address shows "This build has no server address..." and sends nothing.
- Push: the shipped server registers only a fake push provider. No real push is delivered until an organization configures one. Everything else works without push.
- Before rollout, a person at the adopting organization runs `docs/install/mobile-verification-checklist.md` on real phones.
- The mobile web target (a test target, not for field use) was built with `expo export` and walked live in R5. The walk covered sign-in, a refused wrong password, the second factor, PIN setup, My day and a full download. See the acceptance record (F1944).
- The demo release copy on a fresh seed (MR8-28) was recorded by the Orchestrator from a fresh database at 29e1e0af: Runs\Run17\demo-output\Run17_Walkthrough_Full.mp4 (117 s, 12 narrated steps plus a 9-screen Run 17 tour, zero failed requests).

## 7. Owed human checks

- Review packets: `docs/release/review-packets/` (index `README.md`).
- 87 items in 10 packets: counsel 25, food safety person 11, metrologist 4, floor practitioner 6, customer validation 3, planner 1, QA lead 5, Orchestrator 12, storeroom lead for FIFO costing 7, mobile adopter 13.
- Every item is UNVERIFIED. No human input was received: the run inputs folder was empty on 2026-12-07.
- Earlier owed checks stay owed: Part 3 of the core notes, part 6 of `Run15_ReleaseNotes.md`, part 5 of the Run 14 pack notes, and the per-pack tables in the core notes.
- Core notes Part 3 names some checks for "the build team, in Run 17": install on a clean host, upgrade between releases, the no-outbound-call test, restore on a clean host, and some live checks. The Run 17 records do not show them done.

## 8. Upgrade and install

Verified to exist in the repository on 2026-12-07:

- Install: `docs/install/README.md`, `docs/install/mobile-build.md`, `docs/install/mobile-reachability.md`, `docs/install/mobile-verification-checklist.md`.
- Runbooks: `docs/runbooks/upgrade.md`, `docs/runbooks/restore.md`, `docs/runbooks/release.md`, `docs/runbooks/key-rotation.md`, `docs/runbooks/incident.md`, `docs/runbooks/tenant-offboarding.md`, `docs/runbooks/performance-baseline.md`, and the others in `docs/runbooks/README.md`.
- Also: `docs/browser-support-matrix.md`, `docs/scanning-verification.md`, `docs/security/`.

Run 17 upgrade points:

- **Migration M293 is the only new migration in Run 17** (`20261206000293_M293_AuditPartitionCoveredMonthSkip`). It lets the audit partition job skip a month already covered. No new table.
- The existing upgrade notes in the core notes still apply, including the .NET 10.0.15 runtime on every machine.
- Existing organizations get a draft of the corrected stock value KPI definition (FX17-14). It takes effect only when a person approves it, and approval needs a second person. Until then the old text shows.
- API: TeamGrantWarningView.Code is now nullable (a relaxing change). New audit event `reporting.kpi.definition_note_corrected`.
- A hosted organization can no longer save a loopback, private or link-local mail server (S17-3).
- With `Notifications:PublicBaseUrl` set, the OIDC redirect uses that public address (S17-4). **Check before upgrading:** `PublicBaseUrl` (`WW_PUBLIC_URL` in the packaged edition) must equal the origin that serves `/api/v1/auth/sso`, and the callback registered at each identity provider must match it. Otherwise company sign-in fails. See the env file table in `docs/install/README.md`.
- A tenant export no longer carries token hashes or protected secrets. On import, a webhook subscription arrives revoked and must be registered again (S17-14, F1937).
- A wrong current password on a password change counts as a sign-in failure (S17-8).
- `seed-dev` and `seed-perf` refuse any database that is not a run-scoped dev database (S17-20).
- A mobile release build needs `EXPO_PUBLIC_API_BASE` set at build time (FX17-21).
- The audit default-partition move is an operator command, dry run by default (FX17-20).

## 9. Licence

- The product is licensed under the Functional Source License (FSL).
- `mobile/LICENSE` names the FSL and points to the root LICENSE file.
- The Expo app template's MIT notice is kept in `mobile/THIRD_PARTY_NOTICES.md`.
- **The repository root LICENSE is in place (Run 20, closes F1924):** FSL-1.1-ALv2 with the official text, "Copyright 2026 Elijah Goodin". The licensor moves to the LLC when it is formed (written copyright assignment). Names and logos are not licensed (TRADEMARKS.md).

## 10. Addendum: 1.0 install kit (Run 18)

Run 18 adds a way to install 1.0 in Azure or AWS with a script and a guide. **It was proven by dry run only**: template builds and lints, the install scripts' dry runs with FAKE inputs, and unit, integration and end-to-end tests of the product changes. No cloud account was used and nothing was deployed; what a real deployment must still prove is listed as **live-proof owed** in docs/install/kit-verification.md.

- **Azure kit** (deploy/azure, docs/install/azure.md): Bicep for Container Apps (API, Worker, web, tools job), PostgreSQL 18 flexible server (or a VM fallback), Key Vault, blob storage and Azure Files, Front Door; install.ps1 and install.sh with what-if and a typed yes.
- **AWS kit** (deploy/aws, docs/install/aws.md): Terraform for ECS Fargate, RDS for PostgreSQL 18 (or an EC2 fallback), Secrets Manager, S3, EFS, ECR, an Application Load Balancer with ACM; the same scripts' behaviour.
- **Product changes for the cloud** (all red-first tested):
  - several API copies behind a load balancer: the intake link QR token, the mobile quarantine window, the nightly records start and the TOTP step claim are kept in the database (migration M294); per-copy request limits documented (docs/install/scaling.md);
  - database bootstrap without a superuser (`bootstrap-managed`, `bootstrap-verify`; docs/install/database-bootstrap.md) and database TLS settings;
  - file and backup storage on Azure Blob or S3 (`Storage:Provider`; docs/install/storage.md), shown on the About page;
  - the client address behind cloud load balancers (Web:TrustedProxies with networks, Web:ForwardLimit) and a web proxy edge mode.
- **Facts used:** PostgreSQL 18.6 is offered by both managed services according to their documentation read on 2026-12-08 (docs/install/managed-postgres-versions.md), not verified by deployment.
- **Mobile:** docs/install/mobile-build-guide.md tells an adopter how to build the app for their own server; verified by automated tests and simulators only, no real-device tests, no app store publishing.
- **Rulings given 2026-12-12 (close the two items carried from Run 17):** the root LICENSE is added (see section 9), and every pack that was built (Safety, Fleet, Healthcare, HVAC and refrigerant, Food, Regulated records) and FIFO inventory costing are part of 1.0. The owed human and counsel checks in section 7 still stand: no pack claims standards text, compliance or practitioner sign-off.
