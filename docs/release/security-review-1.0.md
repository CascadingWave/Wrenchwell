# Wrenchwell 1.0: whole-product security review (Run 17, workstream D)

**Status:** written in Run 17 round R5, 2026-12-07, from the Developer's records. Gate 4 has not run yet.
**Sources:** `Runs\Run17\work\dev_status.md` (section "R4 security review" and the R3 scan line), `docs/requirements/run17-decision-register.md` (F1927 to F1940), the Run 17 R4 test classes named below, `scripts/ops/vuln-exceptions.txt`, `docs/release/known-issues.md`.
**Base:** main a0c78fe7. Branch feature/20261206-wrenchwell-run17.

This is a review record. It is not a certification. No person outside the build has reviewed it.

## 1. How the review was done

- Four Compliance/Security Engineer subagents read the code. They were read-only. They ran on 2026-12-07 from about 03:30 to 03:45.
- Each read its role file first (`docs/podium/roles/compliance-security-engineer.md`).
- Reviewer groups, as recorded in dev_status:

| Reviewer | Areas |
|---|---|
| a53027fd | identity and sessions; mobile |
| a35c6b51 | tenant isolation and RLS; object-level authorization |
| afef2de6 | signatures and audit; retention and export; file handling |
| a15a4614 | SQL and input handling; secrets and configuration; supply chain (static) |

- Overall result: no Critical finding, no High finding, no cross-org path found.
- 341 tables were checked. Every app table has ENABLE and FORCE row-level security.
- 1381 routes were checked. Every route carries an access marker.
- 21 findings were raised (S17-1 to S17-21). One more (S17-22) was found later by an R4 helper and recorded in F1940.
- QA Engineer subagents wrote red-first tests for each fix (a4151583, a755d965). Two Developer helpers made the fixes (ae24b1b1, a5fb28a9).
- The R4 fixes are in commit **10fba22a** (dev_status STOP IDLE line, 07:34). The red tests were grounded at 89d6c1fd (each test file header says so).

### Reading the tables

- **Sev** is the reviewer's severity. **Conf** is Confirmed or Plausible.
- **Amplified** is the reviewer's flag against the domain amplification criteria. The Orchestrator, not the reviewer, sets Tier 1 or Tier 2 at Gate 4. This document does not tier.
- **Fixed** means code changed in 10fba22a and a red-first test now passes. Each fix is also "resolved, not yet live-verified": dev_status shows no exercise of these fixes on a running stack.
- **live-auth-owed** marks a fix proven by a static check only (a source scan or a script read). It stays marked until a person or a live run exercises it.
- **Carried** means not fixed in Run 17. The reason comes from F1940 unless stated.
- The area of each finding is this document's grouping. dev_status records reviewer groups, not one area per finding.

### Suite results for the fixes (from dev_status)

- Integration, Run17 folder at R4: 82/82.
- Structural, R4 classes: 8/8. All 2726 structural tests green in 8 shards (before the R4 classes).
- Frontend at R4: 46/46.
- Identity classes after the R2 fix round: 34/34.
- None of these is the Gate 4 full regression. Full regression of record, package Stage 7 order (driver g17reg.ps1, tag f17, 2026-12-07 12:52 to 2026-12-08 00:49, at 89e5c671; backend, mobile and frontend/src unchanged since then up to 29e1e0af): every step passed (details in Wrenchwell_1.0_Acceptance.md). E2E chain alone on fresh databases at the final head 29e1e0af (2026-12-08 04:19 to 05:14): desktop 263 passed, 1 skipped, 0 failed (28 min); phone 48/48 (3.4 min); demo 54/54 (21 min).

## 2. Findings by area

### 2.1 Identity and sessions

Reviewed: sign-in, TOTP and its replay rule, lockout, password change, operator enrolment, badge sign-in, single sign-on redirect, session limits.

| Id | Sev | Conf | Amplified | Where | Finding | Status | Test |
|---|---|---|---|---|---|---|---|
| S17-1 | Medium | Confirmed | no | Platform/OperatorAuthService.cs:88-126 | An operator enrolment ticket could be used again after enrolment (10 min). | Fixed, 10fba22a. A ticket opens nothing once a verified factor exists. | Run17RoundR4IdentityTests (two S17-1 cases) |
| S17-4 | Medium | Plausible | no | Api ConfigEndpoints.cs:225 | OIDC redirect_uri was built from Request.Scheme, so it was http behind a TLS proxy. | Fixed, 10fba22a. Uses the public base URL when set. | Run17RoundR4MailSsoTests (S17-4 case) |
| S17-8 | Low | Confirmed | no | Identity UserAndRoleServices.cs:671; RequestLimits.cs:150 | Own password change had no failure counter and no rate limit. | Fixed, 10fba22a. A wrong current password counts as a sign-in failure; the route has the credentials policy. | Run17RoundR4IdentityTests (S17-8 cases) |
| S17-9 | Low | Confirmed | no | SignInService.cs:91, :337 | A locked account answers 423; an unknown email answers 401. This tells them apart. | Carried (F1940). The user-facing lockout message is kept. | none |
| S17-10 | Low | Confirmed | no | BadgeService.cs:85-109 | Badge limiter keyed by the client device id; the dictionary had no bound. | Fixed, 10fba22a. The key carries the source address; aged-out keys are removed on their next check. Carried part (F1940): keys never checked again are not swept. | Run17RoundR4IdentityTests (S17-10 cases) |

Also in this area:
- FX17-2 (F1901, RS identity): the E2E sign-in wait was removed without a product change. Run17RoundR1IdentityTests (1/1) proves the TOTP replay rule holds under the Production environment. Run17RoundR1Tests S1 proves no configuration key or environment branch can skip it. Commits b8a18897 (red), 2fcf0ee9 (code).
- R2F-3 and R2F-6 (F1932, RS privacy): training details on team-join and role-grant warnings need the actor's own qualifications.view grant at every warned site. Green in the R2 fix round (identity classes 34/34). Commit: red-first cadc4d49, fix 214b99ee.
- Info (recorded, not a finding to fix): single sign-on skips the app's own MFA (ruled earlier).

### 2.2 Tenant isolation and RLS

Reviewed: row-level security on every app table, the app database role, cross-org reads and writes.

- No finding. 341 tables have ENABLE and FORCE RLS. No cross-org path was found.
- Info: the ww_app role reads org columns (by design).
- Info: the audit_chain_head table has an UPDATE grant (a design limit).
- Each R2 and R4 write-path test includes a cross-org case (404) where the entry asks for one (for example FX17-10-AC3, FX17-11-AC3, Run17RoundR4DataOfflineMarkTests cross-org control).

### 2.3 Object-level authorization

Reviewed: per-site and per-record checks in services; the access marker on every route (1381 routes).

| Id | Sev | Conf | Amplified | Where | Finding | Status | Test |
|---|---|---|---|---|---|---|---|
| S17-11 | Low | Confirmed | no | Mobile OfflineDocumentMarkService.cs:28-56 | A user could mark or unmark offline documents at another site. | Fixed, 10fba22a. Needs documents.edit at the asset's site. | Run17RoundR4DataOfflineMarkTests (4 cases incl. cross-org control) |
| S17-12 | Low | Confirmed | partly (regulated inspection record) | Scheduling InspectionService.cs:288/516/640 | A certificate or addendum file id needed only to exist in the org. | Fixed, 10fba22a. The file must be attached to the inspection's own work order. | Run17RoundR4DataInspectionFileTests (7 cases) |

Also in this area:
- FX17-12 (OR53, RS cost visibility): FIFO-derived costs show only to all-sites cost holders. Red 6d8511b0, code 84260f0c, integration Run17 folder 40/40 at R2.
- FX17-18 (OR59, OR66): training state only for qualifications viewers. Same commits.
- R2F-9 carried with reason (dev_status): the cost-visibility gate follows the latest cut-over method. It over-hides average-era rows after a switch to FIFO. This is conservative; no change.
- Info: per-record site scoping depends on the services. The reviewer suggests a structural test. Not built.

### 2.4 Signatures and audit

Reviewed: the append-only audit trail and its hash chain, the audit time source, signature time of record, the audit repartition command, tenant import.

| Id | Sev | Conf | Amplified | Where | Finding | Status | Test |
|---|---|---|---|---|---|---|---|
| S17-6 | Medium/Low | Confirmed | yes (audit back-dating) | Audit AuditWriter.cs:120 | Audit occurred_at comes from the host clock; there is no database floor. | Carried (F1940, RS). The integration suites pin fake 2027 clocks into audit times, so a DB clock plus a floor trigger needs a test-clock redesign first. The hash chain still proves the order. | none |
| S17-7 | Low | Confirmed | no | Run17 AuditDefaultRepartition.cs | The chain check required by F1912 was missing, and the DDL run left no record. | Chain check fixed in the R2 fix round as R2F-1 (lock first, per-org chain verify before and after, refusal chain_broken; F1930, F1931; red-first cadc4d49, fix 214b99ee). The record of the run was still missing at R4 and was added at Gate 4 (G4-2, F1945): one `audit.default_repartitioned` event per organization whose rows moved, and organizations counted inside the lock are verified too. | Run17RoundR2FixAuditRepartitionTests; Run17Gate4Tests (G4-1, G4-2) |
| S17-15 | Low | Plausible | no | Tools TenantImport.cs:161-331 | The tenant import commits before it checks the chain. | Carried (F1940). Operator-only. | none |

Also in this area:
- FX17-20 (F1704 follow-on, F1906, F1912, RS tamper resistance): audit rows in the default partition move only by a guard-preserving detach and attach command. No guard is lifted. Migration M293 lets ensure_partitions skip a covered month. Red 6d8511b0, code 84260f0c.
- F1927: one narrow exception in the Run 9 audit delete scan for the repartition command's DETACH. A new control test proves other audit deletes are still found.
- Info: offline PIN signatures are trusted (ruled earlier).

### 2.5 Retention and export

Reviewed: legal holds, purge policies, queued export retention, the tenant export.

| Id | Sev | Conf | Amplified | Where | Finding | Status | Test |
|---|---|---|---|---|---|---|---|
| S17-5 | Medium | Confirmed | yes (retention, legal hold) | RetentionService.cs:1013-1019; M001:111-113 | A hold on an asset or a user protects only that row, not the records of that asset or user. | Carried (F1940, RS ruling for Scott). PLT-23-AC7 names the row. A correct fix needs a per-record-type mapping in the service and the database guard. Purges already need an approved two-person policy, and the default after expiry is keep. | none |
| S17-13 | Low | Confirmed | yes (retention) | Reporting ReportExportRequestService.cs:500 | Export bytes were cleared one day early (<= and the UTC date). | Fixed, 10fba22a. Uses the organization's business date and strictly before. F1938 aged four Run 7 test stamps by one more day. | Run17RoundR4DataExportSweepTests (2 cases) |
| S17-14 | Low | Confirmed | no | ExportService.cs:43-55 | The tenant export included token hashes and the webhook secret ciphertext. | Fixed, 10fba22a. *_token_hash and *_protected columns are left out. Follow-on F1937: the import makes such rows consistent (a webhook subscription arrives revoked). | Run17RoundR4DataExportSecretTests (3 cases); import side Run17RoundR4ImportTests (structural, source-level): **live-auth-owed** |

Also in this area:
- F1937 carries a Tier 2 test gap: the tenant import has no round-trip integration test.
- Info: a purge policy can be reused without a fresh preview (a design question).
- Info: domain-rules rule 3 omits the Run 8 mobile purges.

### 2.6 File handling

Reviewed: upload ownership, attachment of files to records, download headers, the PO print view.

| Id | Sev | Conf | Amplified | Where | Finding | Status | Test |
|---|---|---|---|---|---|---|---|
| S17-16 | Low | Plausible | no | Retention FleetDriverService.cs:764/819 | The DVIR defect photo file id was not validated. | Fixed, 10fba22a (F1939, conservative). A photo is accepted only as the caller's own upload, attached to nothing, and not held; else 422. | Run17RoundR4DataDvirPhotoTests (4 cases) |
| S17-17 | Low | Plausible | no | po-print.ts:31 with deploy/Caddyfile | Caddy frame headers block the PO print iframe in the installed edition. | Carried (F1940). Plausible only; a srcdoc fix is suggested. | none |

S17-12 (section 2.3) is also a file-handling fix.

- Info: the request attachment download lacks the house headers.
- Info: the PM import preview has a size cap question.

### 2.7 SQL and input handling

Reviewed: raw SQL, LIKE and ILIKE patterns, search length limits.

| Id | Sev | Conf | Amplified | Where | Finding | Status | Test |
|---|---|---|---|---|---|---|---|
| S17-18 | Low | Confirmed | no | ConfigChangeLog.cs:61; SiteService.cs:71 | LIKE without wildcard escaping and with no length cap. | Fixed, 10fba22a. Wildcards match literally; at most QueryMax characters. | Run17RoundR4DataSearchTests (4 cases) |
| S17-22 | Low (Developer's rating: a search containing % or _ finds nothing; no data is exposed and no tenant boundary is involved) | Confirmed by reading | no | WorkOrderLookupService, WorkOrderPartLines, WorkOrderService | EscapeLike is used with the two-argument ILike (Npgsql sends ESCAPE ''), so a search with % or _ finds nothing. | Fixed at Gate 4 (G4-5, F1945): the three-argument ILike with the backslash escape in every search that escapes its input (work order list, lookup and part lines, requests, checklist templates, pack records, report people search). | Run17Gate4Tests G4_5 (structural theory and integration) |

### 2.8 Secrets and configuration

Reviewed: outbound mail settings, logging of exceptions, dev seed tooling, keys and CI configuration.

| Id | Sev | Conf | Amplified | Where | Finding | Status | Test |
|---|---|---|---|---|---|---|---|
| S17-3 | Medium hosted / Low | Plausible | no | Notifications MailSettingsService.cs:35-42, MailTransport.cs | The org mail server host and port allowed SSRF and port probing in the hosted edition; error texts differed. | Fixed, 10fba22a. A hosted org cannot use a loopback, private or link-local host; one generic failure reason. | Run17RoundR4MailSsoTests (3 S17-3 cases) |
| S17-19 | Low | Plausible | no | several *Registration.cs jobs | Full exceptions were logged; mail text can hold addresses. | Fixed, 10fba22a. Jobs log the error type only. | Run17RoundR4ScanTests (structural scan with planted controls): **live-auth-owed** |
| S17-20 | Low | Confirmed | no | Tools Program.cs:83-92 | seed-dev had no production guard. | Fixed, 10fba22a. DevSeedGuard refuses anything but a run-scoped dev database (seed-dev and seed-perf). | Run17RoundR4Tests G1, G2 (structural): **live-auth-owed** |

Info (recorded):
- The CI throwaway Postgres password is in ci.yml. CI only. Orchestrator disposition: Accepted. It is a throwaway CI-only database password, not a product secret; a generated secret per job is suggested for a later run.
- DataProtection keys are unencrypted without a certificate (C-15).
- Cryptography.Xml 10.0.13 against runtime 10.0.14. The backend scan reports 0 vulnerable (section 3).

### 2.9 Supply chain

Reviewed: the release scan and gate, the exceptions file, the licence register, the three dependency scans.

| Id | Sev | Conf | Amplified | Where | Finding | Status | Test |
|---|---|---|---|---|---|---|---|
| S17-2 | Medium | Confirmed | no | scripts/ops/release-scan.sh:33-38 | The release gate never audited mobile/; the exceptions file was never read for it. | Fixed, 10fba22a. The scan runs npm audit in mobile/ with the same threshold and exceptions file, and fails closed. | scripts/ops/tests/release-scan-mobile-r17.test.mjs (static and behaviour cases; behaviour cases skip without bash) |
| S17-21 | Low | Confirmed | no | docs/licence-register.md | @noble/curves and react-native-view-shot are missing from the licence register. | Fixed in Run 17 R4: both licences read in the installed packages (MIT: Paul Miller; Gaetan Renaudeau) and registered in docs/licence-register.md on 2026-12-07; both packages were already in the app before Run 17 (not new). |

See section 3 for the scan numbers.

### 2.10 Mobile

Reviewed: the server address, push registration, offline grants and signatures, the mobile dependencies and licence.

- No mobile app finding was raised in the S17 table. S17-11 is in the server's Mobile module (section 2.3).
- FX17-21 (F1910, F1926, RS identity): a release build has no localhost fallback and no runtime server address field. Red 493ea823, code 513416ae, jest serverAddress.r17 green.
- FX17-22: with no push provider the app asks no permission and registers nothing. jest noProvider.r17 4/4. The shipped server registers only a fake push provider.
- FX17-24: the real-server contract test ran with WW_CONTRACT=1 against API 5472 on a fresh database: 9/9, including failed_attempt.
- FX17-25: lockfile update inside the declared ranges (commit 10ad8987). See section 3.
- FX17-27 (F1911, F1924): mobile/LICENSE names the FSL; the Expo template MIT notice is in mobile/THIRD_PARTY_NOTICES.md.
- Info: an offline grant outlives a revoke until it expires (ruled earlier).
- Device-owed checks (encrypted store unreadable on a phone, blank app-switcher image, fingerprint re-enrolment, real push tap, storage limits) are not testable here. They are in `docs/install/mobile-verification-checklist.md`.

## 3. Dependency scans (R4, about 07:10 on 2026-12-07)

| Part | Command | Result |
|---|---|---|
| Backend | `dotnet list package --vulnerable --include-transitive` | 68 projects, 0 vulnerable |
| Frontend | `npm audit` (production and all) | 0 |
| Mobile | `npm audit --omit=dev` | 20 moderate (minimatch and glob under expo), 0 high, 0 critical |

Mobile, from the R3 lockfile update (FX17-25, commit 10ad8987):
- `npm audit --package-lock-only` went from 26 findings (1 critical, 1 high, 23 moderate, 1 low) to 22 moderate, none high or critical.
- Updated: cross-spawn 7.1.2 (MIT), ws 7.5.14 and 8.23.1 (MIT), node-forge 1.4.4 (BSD-3-Clause OR GPL-2.0), terser 5.51.4 (BSD-2-Clause). All inside the declared ranges.
- Proven on the new lock: npm ci, tsc, gen-api check, jest 173 suites, 960 passed, 8 pending.
- Carried: the minimatch and glob moderates. They are fixed only in minimatch 11 and glob 14, which come with a jest and Expo SDK major upgrade. npm overrides are refused for the release. Build and test tooling only; nothing in the app bundle.

Accepted-risk lines:
- `scripts/ops/vuln-exceptions.txt` holds no active exception line. FX17-25 removed four lines because those findings are fixed: cross-spawn and ws (from Run 16, expiry 2027-03-31) and node-forge and terser (added in R4 for S17-2; their expiry is not recorded in the sources).
- The release gate blocks only on high and critical. The carried moderates need no line.

SonarQube: not available. No `wrenchwell-sonar` container was running and nothing listened on the port. Recorded as accepted by the Orchestrator.

## 4. Items carried (F1940)

All are Tier 2 unless the Orchestrator rules otherwise at Gate 4.

| Item | Reason |
|---|---|
| S17-5 legal hold covers only the held row (RS, ruling for Scott) | PLT-23-AC7 names the row. A correct fix needs a per-record-type mapping in the service and the database guard. Purges already need an approved two-person policy; the default after expiry is keep. |
| S17-6 audit occurred_at from the host clock (RS) | The integration suites pin fake 2027 clocks into audit times. A DB clock plus a floor trigger needs a test-clock redesign first. The hash chain still proves the order. |
| S17-9 locked account distinguishable from unknown email | The user-facing lockout message is kept. |
| S17-15 tenant import checks the chain after commit | Operator-only. |
| S17-17 PO print iframe under the installed edition's frame headers | Plausible only; srcdoc fix suggested. |
| Badge limiter keys never checked again are not swept | A key is removed on its next check (S17-10 fix). |
| MailTransport still gives distinct SMTP error texts (final review) | Low; hosted edition only; the save and test-send paths already give one generic connect failure (S17-3). |
| SSO redirect from PublicBaseUrl (final review) | Configuration, documented in the release notes upgrade section and the install env table (item 6). |
| Job logs keep the exception type only (orchestrator R3-R5 gate item 10) | Low. This is the S17-19 intent: no personal data in logs. The job is named by its logger category. |
| S17-8 wrong current password counts toward lockout (orchestrator item 7) | By design, RS identity: a session holder can lock the owner out; conservative, because the lockout protects the credential. |

Note: run17-rounds.md R4 says Confirmed High and Medium product defects are fixed in this run. S17-5 (Medium, Confirmed) and S17-6 (Medium/Low, Confirmed) are carried instead, with the reasons above. Both are domain-amplified by the reviewer. Orchestrator ruling: Tier 2, carried to Scott as RS rulings (legal hold coverage per record; audit occurred_at from the database clock with a floor trigger). Not fixed in 1.0 because both need a test-clock redesign or a per-record-type mapping with the database guard; recommended for 1.0.1.

## 4a. Gate 4 Compliance/Security Engineer pass (F1945)

The pass covered every area of the diff a0c78fe7..1ed17eb5. Its findings and the Stage 7 headers check were fixed in the autonomous fix loop, with red-first tests by the QA Engineer (commit 69fbf5e7).

| Id | Finding | Outcome | Test |
|---|---|---|---|
| G4-1 | The repartition command exited 0 when the chain did not verify after the move. | Fixed: it now exits 3 with a FAILED line. | Run17Gate4Tests G4_1 |
| G4-2 | The repartition left no audit record. An organization whose first default row arrived after the pre-lock listing was never verified. | Fixed: one `audit.default_repartitioned` event per organization (system actor, months, rows), and every organization counted inside the lock is verified after the commit. | G4_2a (structural and integration), G4_2b |
| G4-3 | An existing certificate entered without a work order accepted another person's unattached file. | Fixed: only the caller's own unattached upload passes (as S17-16). Attaching the file to the certificate on save is not done; the reference stays the caller's own file. | G4_3 and its control |
| G4-4 | Tenant import recorded the subscription's creator as the person who revoked it. | Fixed: the system actor revokes it. | G4_4 |
| G4-5 | Escaped searches used the two-argument ILike. | Fixed in 7 files; this also resolves S17-22. | G4_5 |
| G4-6 | The dry run locked every audited write. | Fixed by the orchestrator's R3-R5 gate ruling (items 2 and 9). The dry run is read-only: no lock and no chain pre-verification (a verification writes audit rows). The apply still locks first (R2F-1) and counts again under the lock. | G4_6 and OR_9 (integration); FX17_20 now runs the apply |
| H1 | No `Cache-Control: no-store` on API answers, in the packaged edge or the API. | Fixed in the API: every /api answer without its own value gets `no-store`, refusals included. | H1 tests and the download control |
| H2 | The local and E2E static server did not send the edge's security headers. | Fixed: `scripts/serve-static.mjs` reads the `(security-headers)` snippet of `deploy/Caddyfile` (one source of truth), so every E2E run is under the real CSP. | serve-static-headers-r17.test.mjs |

The packaged edge (`deploy/Caddyfile`) already sent CSP with `frame-ancestors 'none'`, `X-Frame-Options DENY`, `nosniff` and `Referrer-Policy`, and removed `Server`. The live check of the installed edge itself (Caddy in Docker) is not run in this run, because compose is not allowed here: `live-auth-owed`.

## 4b. Orchestrator R3-R5 gate items (reviewed head 1ed17eb5; F1946)

| Item | Outcome | Test |
|---|---|---|
| 1 (RS identity) Badge address bucket blocked a NAT site after 5 mis-scans | Fixed: the address bucket allows 5 x the device threshold (BadgeAttemptLimiter.AddressFactor). The per-device limit is unchanged. | OR_1 (integration); S17_10 rotation now at 5 x (disclosed) |
| 2 and 9 Dry run locked and pre-verified | Fixed: the dry run is read-only (see G4-6). | G4_6, OR_9 |
| 3 (RS audit) team.role_granted warned_count depended on the actor | Fixed: counted from the full findings before the privacy view. Only the answer is generic. | OR_3 (structural and integration) |
| 4 PeopleSearch timer fired after reset, close or destroy | Fixed: `cancel()` and `reset()`, called when the form opens or closes and when the page is destroyed (alerts, executive summary, schedules). | OR_4 (frontend) |
| 5 `loaded` set after a failed load | Fixed: set only on success, so the next open asks again. | OR_5 (frontend) |
| 6 SSO redirect_uri from PublicBaseUrl | No code change. The install guide env table and the release notes upgrade section say PublicBaseUrl must equal the origin serving /api/v1/auth/sso and match the provider's callback registration. | - |
| 7 Wrong current password counts toward lockout (S17-8) | By design; listed as a ruling for the Orchestrator (RS identity) and in known issues. | - |
| 8 Offline document mark for an asset with no site | Fixed: such an asset needs documents.edit at all sites. A one-site editor gets the same not-found answer as an unknown id (S17-11). | OR_8 |
| 10 Job logs keep the exception type only | Carried, Low (section 4). | - |
| H1b | Every /api answer also carries `X-Content-Type-Options: nosniff` unless it sets its own. | H1 tests |

## 4c. Self-close review (two rounds; F1947, F1948)

Round 1 (on 4f8972e2): the badge address bucket fixes (CR1-3), the seed guard by whole segment (CR1-6), and two comment and doc fixes. The SSO callback finding falls under the orchestrator's item 6 ruling, and the FIFO reversal finding was reviewed with no change (the ledger invariant holds). Round 2 (on db1888f8): a device-less badge request has its own device bucket and no success clears the 5 x address bucket (CR2-1); PeopleSearch stale states (CR2-3); OwnSitesFor for the all-sites fallback (CR2-4); repartition record failures reported with exit code 4 (CR2-5); production-like seed names refused (CR2-6); edge headers on proxied /api answers locally (CR2-8). A ruling is asked of the Orchestrator (RS identity): wrong PINs count toward the address bucket.

Orchestrator rulings at the final review (RS identity): wrong PINs count toward the 5 x badge address bucket (accepted, conservative); a one-site documents.edit editor keeps the S17-11 not-found answer for an asset with no site, and only an all-sites editor falls back (accepted).

## 5. What is still owed

- Done: the Gate 4 Compliance/Security Engineer pass over the whole diff (section 4a, F1945) and the self-close review, two rounds (section 4c).
- Done: the Orchestrator's /security-review at every reviewed head (R2 35ecf4ac, R3-R5 1ed17eb5, final 3dc21ce2 COMPLETE ten areas, deltas 89e5c671, c7eaccf0, 29e1e0af): no findings at any head.
- Done: the one full regression (the regression of record at 89e5c671, with the backend, mobile and frontend/src unchanged up to 29e1e0af) and the E2E chain on the final head 29e1e0af; all green (Wrenchwell_1.0_Acceptance.md).
- Carried test-tooling findings of the code reviews (no product effect): the smoke-headers skip is broader than the GET plus ERR_ABORTED rule; answeredOk covers every GET resource type; the E2E fetch drain uses private Playwright internals; flaky unit test prj-r8 PRJ_LIST.
- Live exercise of every fix above. dev_status shows none. Static-only fixes (S17-19, S17-20, the F1937 import side) stay **live-auth-owed**.
