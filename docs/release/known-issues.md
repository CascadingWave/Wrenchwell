# Known issues, Wrenchwell release 0.2.0

Run 15 (SA17). This file is copied as `known_issues.md` into the validation support package of the release
(`tools/validation-package/build.mjs --known-issues docs/release/known-issues.md`). Add an issue here when it is found;
each entry names the requirement or item id, what happens, and the workaround if one exists. Ids only: no organization
or person names.

## Open issues

Tier 2 follow-ons recorded in the Run 15 decision register (`docs/requirements/run15-decision-register.md`):

- F1691 (FDA-18, number step unit): once a reading unit is stored on a checklist number step that has no unit of its own,
  a later revision of that reading with a different unit is refused 422 `number_unit_mismatch`, so a mistyped unit cannot
  be corrected by revision. Workaround: none built. Follow-on: relax the check to template units only.
- F1704 (audit partitions): the audit partition maintenance skips, with a warning, a month whose rows already sit in the
  default audit partition, instead of failing. Those rows stay in the default partition and remain readable; nothing is deleted.
  Run 17 (FX17-20, M293) added an operator command, Wrenchwell.Tools audit-repartition-default (a dry run by default), that turns the
  default partition into the partition of the months it holds (DETACH and ATTACH in one transaction: no row is written or removed and no
  append-only guard is lifted), verifying each affected hash chain before and after. It refuses when a chain is broken, the months have
  a gap or a partition overlaps; it locks the audit table for the transaction, so it is run in a maintenance window. Workaround: none needed for reading or verifying the audit trail.
- F1622 (work-order signatures): the work-order readable form of signatures is deferred. Workaround: the signatures of a
  work order are read through the work order's signature views and its print.

## Deferred items (not in this release)

Deferred by Run 15 Architecture Addendum PD30; not built, and nothing in 0.2.0 depends on them.

- REC-23 (biometric signatures, priority Could): biometric signing is not offered.
- REC-42 (clock health in the user interface, priority Could): the server clock health check built in Run 9 (PEN-51) is
  unchanged; no new screen ships in 0.2.0.
- REC-55 (signed export manifest with a licensee key, priority Could).
- REC-56 (offline Part 11 style signing, priority Should): offline needs native screens.
- FDA-12 (lubrication points with an approved lubricant per point, priority Could).
- FDA-20 (toxic material storage flag and location check on receipt, priority Could).
- FDA-22 (backflow and drain assets with inspection templates, priority Could).
- FDA-37 (reanalysis trigger notice, priority Should): Pack-2.
- FDA-38 (food safety plan as a document, priority Could): the plan is a reference attribute only.
- FDA-43 (no written procedure found flag on a corrective action, priority Could).
- FDA-44 (changeover record, priority Should): Pack-2.
- FDA-45 (link to the production schedule through the API, priority Could).
- FDA-58 (offline use of calibration, sanitation and release checklists, priority Should): offline needs native screens.
- FDA-50 part: the superseded procedure revision retention anchor is not built.

## Deferred: round R9 not built (Pack-2 Should rows)

Deferred by Owner's answer DEFER (chat, 2026-12-01 19:54 CST; F1714): round R9 was built only on a GO at the R8 boundary (PD30). Candidates for a later 1.1.x pack release.

- REC-54 (protected exports required by the customer, one setting).
- REC-58 (controlled documents with author, reviewer and approver signatures, as data).
- FDA-19 (cleaning and sanitizing agents: supplier assurance document with expiry and SDS link).
- FDA-23 (cold storage device check, data-quality list).
- FDA-29 (impact list since last good calibration).
- FDA-30 (reference standards traceability: an expired standard warns and needs a reason).

## Run 15 K follow-on (F1717): RESOLVED in Run 16 R5 (FX16-33)

- Resolved: the work order start now reads the shutdown prompts under a savepoint (`WorkOrderService.ShutdownPromptsAsync`, FX16-33, commit 44978ba0); a failing read no longer aborts the start. Kept here for the record (OR33); no open issue remains under this heading.

## Run 16 R5: mobile build-time dependency advisories (FX16-52; FX16-51 carried)

- FX16-51 (lockfile-only updates of cross-spawn, ws, node-forge and terser inside their existing ranges) was aborted by its own rule (FX16-51-AC4): the fixed versions are not in the offline package cache of the build machine and the run has no egress, so `npm ci` from the new lock could not run and the 171 jest suites, tsc and the gen-api check could not be proven. The lockfile is unchanged (as at 9601c810); package.json is unchanged; no overrides. FX16-51 is carried.
- All 24 advisories of `npm audit --package-lock-only` stay open (1 critical, 1 high, 21 moderate, 1 low), all in build, dev-server and test tooling; nothing of them ships in the app bundle or runs on a device or server:
  - cross-spawn 7.0.6, critical (fixed 7.1.0, inside the existing ^7 ranges): @expo/spawn-async, @react-native/debugger-shell, execa, foreground-child.
  - ws 8.22.2 and 7.5.13 (five nested copies), high (fixed 8.23.0 and 7.5.14, inside the existing ranges): jsdom, @expo/cli, metro, @react-native/dev-middleware, react-devtools-core, react-native.
  - node-forge 1.4.3, low (fixed 1.4.4): @expo/code-signing-certificates, @expo/cli.
  - terser 5.51.2, moderate (fixed 5.51.3): metro-minify-terser.
  - minimatch (10.2.6 root, 9.0.9 nested) and glob (13.0.7 root, 10.5.0 nested) with 15 dependent jest and expo packages (@jest/*, babel-jest, jest-*, test-exclude, babel-plugin-istanbul, @expo/fingerprint, expo), moderate (20 advisories): fixed only in minimatch 11 and glob 14.
- Release gate exception lines (scripts/ops/vuln-exceptions.txt, RS for the Orchestrator): `cross-spawn | orchestrator | ... | 2027-03-31` and `ws | orchestrator | ... | 2027-03-31`, so the gate does not block on the High and Critical while the lockfile update is owed.
- The minimatch and glob fix needs minimatch 11 and glob 14. Those come only with a jest and expo major upgrade, or with npm overrides that force them under packages that declare older ranges. The audit's own suggestion is a downgrade (expo 52, jest 30.4.2), overrides are refused for the release (they bypass the ranges the packages were tested with), and the Expo and jest upgrade is a project of its own.
- Decision: the moderates are accepted for this release as build-time advisories; revisit at the next Expo SDK and jest upgrade, and at once if any of them becomes High or Critical. The cross-spawn and ws lockfile update (FX16-51) is the first item of the next round with package egress or a filled cache; the two exception lines expire on 2027-03-31.

## Run 16 Gate 4: the mobile generated API types lag the OpenAPI document (pre-existing)

- `mobile/src/api/schema.d.ts` is generated from `docs/api/openapi.v1.json` (`npm run gen-api`; `npm run gen-api:check` is the drift gate). The committed types were already behind the document at the Run 16 base 9601c810 (routes of Runs 12 to 15, for example the refrigerant, healthcare, lockout and fleet routes, are in the document and not in the types), so the check was red before Run 16; Run 16 added its routes to the document (PLT29_AC3) and did not regenerate the types, because regenerating rewrites most of the file (about 17,000 changed lines) beyond this run's scope and the mobile app does not call those routes.
- Revisit: regenerate the types in the next run that changes the mobile app, then run the mobile tsc and jest; until then the drift gate stays red. Tier 2.


## Run 16 Gate 4: E2E first-run failures in the full regression (accepted, no fix round; user decision 2026-12-06 17:15 CST)

- The ONE full regression on 0b7d4042 ran the whole E2E chain once on the fresh database wrenchwell_20261204_run16_dev_g4: desktop 17 failed / 1 skipped / 23 did not run / 230 passed; phone 7 failed / 47 passed; demo 7 failed / 28 passed. Run 15 baseline: desktop 14, phone 7, demo 7 failed.
- Run 9 group (F1731, open since Run 13b): run9-g4 and run9-r2..r7 (desktop 7, demo 7) and the run9-r2 phone check (1) need the "Press 4" fixtures the dev seed no longer has.
- Spec order: the Run 12 negatives (run12-r2..r6 desktop) and phone width checks (run12-r1..r6 phone, 6) need the demo chain data, and the chain ran desktop and phone before demo.
- Order and slowness effects: run3-r7a (480 s timeout) and run12-r2 (120 s timeout) with about 28 s waits for a fresh one-time code per sign-in; run4-r1 (the shutdown row shows an "E2E Site" made by an earlier spec instead of North Plant) and run7-r3 (an imported person not found as invited after earlier specs). Not re-run on a fresh database (no further test round, user decision).
- Run 16-owned: run16-r1-fifo and run16-walkthrough answered 409 storeroom-other-site in the desktop project because the shared helper placed the work order at the first lookup location, which an earlier spec can put at another site. Test-only fix F1883 (the order is placed at the bin's site) is committed UNVERIFIED: the E2E chain was not re-run after it (user decision). Both specs passed on a fresh database on 2026-12-04. The Run 16 walkthrough has no fresh-database pass in this regression (the chain's walkthrough step matched no spec on Windows, a harness slip). Revisit: run the walkthrough and run16-r1-fifo on a fresh database before the demo. Tier 2.

## Run 17 R3: the repository root LICENSE (F1924, RS licence): CLOSED in Run 20

- The product is licensed under the Functional Source License (FSL), but the repository has never had a root LICENSE file with its text and
  this run adds none: the exact FSL variant (for example FSL-1.1-MIT or FSL-1.1-ALv2), the licensor name and the verbatim text are the
  licensor's to supply, and licence text is not written from memory. Owed: CascadingWave adds the root LICENSE before the 1.0 release.
- Meanwhile mobile/LICENSE (until Run 17 the Expo app template's MIT text, which was never the app's licence) names the FSL and points to the
  root file, and the Expo template's MIT notice is kept in mobile/THIRD_PARTY_NOTICES.md. A structural test (Run17RoundR3Tests S1) keeps this
  line in place until the root LICENSE exists.

## Run 17 R3: mobile build-time advisories after the FX17-25 lockfile update

- FX16-51 is done in Run 17 (FX17-25): with the online registry the lockfile now has cross-spawn 7.1.2 (MIT), ws 7.5.14 and 8.23.1 (MIT), node-forge 1.4.4 (BSD-3-Clause OR GPL-2.0) and terser 5.51.4 (BSD-2-Clause), all inside the ranges the packages declare; `npm ci`, `tsc --noEmit`, `npm run gen-api:check` and the full jest suite (173 suites, 960 passed, 8 pending) pass on it. `npm audit --package-lock-only` went from 26 findings (1 critical, 1 high, 23 moderate, 1 low) to 22 moderate, none high or critical; the cross-spawn, ws, node-forge and terser exception lines are removed from scripts/ops/vuln-exceptions.txt.
- Carried: the 22 moderate advisories of minimatch and glob under jest and expo (build and test tooling only, nothing in the app bundle). They are fixed only in minimatch 11 and glob 14, which arrive with a jest and Expo SDK major upgrade; the audit's own suggestion is a downgrade, and npm overrides are refused because they bypass the ranges the packages were tested with. Revisit at the next Expo SDK upgrade, and at once if any becomes high or critical. The release gate (which now audits mobile/, S17-2) blocks only on high and critical.

## Run 17 R5: mobile web target observations (F1944; Tier 2 unless the Orchestrator rules otherwise; the web target is a test target, D30)
- On a plain-HTTP origin that is not localhost, the browser gives no WebCrypto (`crypto.subtle`), so PIN setup fails silently: nothing
  navigates and no message is shown. A same-origin serve on localhost or over HTTPS works. Production phone use is the native app, and the
  web target says "Test target, not for field use". Workaround: serve the web export over HTTPS or on localhost.
- Each sync pass downloads the whole asset collection again (no cursor on `collection=asset`: 340 rows per pass in the walk). This is
  correct, but it costs bandwidth on a large organization. It was observed only; no change in 1.0 (no speculative rewrite).

## Run 17 Gate 4: orchestrator review items recorded without code change
- S17-8 by design (RS identity, a ruling for the Orchestrator): a wrong current password on a password change counts toward the lockout.
  A person holding a signed-in session can lock the account's owner out by guessing. This is the conservative choice, because the lockout protects the credential.
  Workaround: an administrator unlocks the account.
- Carried, Low: background job error logs keep only the exception type (S17-19: no personal data in logs). Diagnosis uses the job name and
  the time of the entry.
- OIDC company sign-in depends on `PublicBaseUrl` matching the origin that serves `/api/v1/auth/sso` and on the provider's registered
  callback (S17-4). This is configuration, not a defect. See docs/install/README.md, the env file table.

## Run 17 Gate 4/5: test tooling carried (no product effect)
- The frontend unit test prj-r8 PRJ_LIST is load-sensitive: it passes alone 3 of 3 and in 2 of 4 full runs. Fix: await the router navigation in the spec.
- The regression driver (g17reg.ps1) marks a step that takes under 5 s as FAIL even when its tests passed; the rule is too strict for small steps.
- The integration core's 5000-row import volume test can exceed a 2 min hang timeout under parallel E2E load; it passes alone with a 15 min hang timeout.
- E2E harness (F1950, F1951): the smoke-headers skip is broader than the GET plus net::ERR_ABORTED rule; answeredOk covers every GET resource type; the
  fetch drain relies on private Playwright client internals (verified on 1.64.1; support.ts stops with an error if they disappear).

## Run 18: cloud install kit (dry run only)

- **Live-proof owed:** the Azure and AWS kits were never deployed (no cloud account); docs/install/kit-verification.md lists every item a live deployment must prove. Needs Owner's approval and a real subscription or account.
- **Key ring certificate protection (C-15) is not wired in the cloud kits** (F2002, Medium, RS secrets): the key ring sits on the platform-encrypted Azure Files share or EFS. Suggested fix: accept a base64 PFX (as Key Vault and Secrets Manager hand it over) in the key ring protection, or decode it in the image start.
- **Per-copy request limits** (F1954): request limits are counted per API copy: with N copies a client can reach N times a per-address limit; the kits divide the totals by the maximum copies; the per-account and per-badge lockouts stay in the database.
- **tenant-import needs a superuser** (session_replication_role), so it does not run on managed PostgreSQL (F1972); import before moving to the managed service or use the container fallback.
- **The fallbacks (Azure VM, AWS EC2)** connect with TLS Prefer inside the private network and you run their patches and backups (F2001, F2010).
- **The first administrator's invitation link** is handed back through the key ring share in the cloud kits and must be deleted at once (F2003).
- **TFLint's AWS ruleset** was not used (it needs a download at init); the bundled terraform rules ran (F2011).
- **Egress scan:** four findings in the API Debug output are pre-existing on trunk (Microsoft.OpenApi strings, the uqr licence row); the storage SDK strings are reviewed allow-list entries (F1992).
- **Carried from Run 17, closed in Run 20 (2026-12-12):** the repository root LICENSE (F1924) is added (FSL-1.1-ALv2, licensor Elijah Goodin) and the pack/FIFO scope ruling is given (all built packs and FIFO costing are part of 1.0).

### Run 18 Gate 4: carried from the security review (docs/release/security-review-run18.md)
- AWS first-administrator link: no safe hand-back yet (CSE-F-1, Medium); aws.md gives a short-lived-instance method and warns against printing it.
- Mobile quarantine (CSE-A-3): fixed in the Gate 4 review fix round (M295 per-device counter; every envelope counts, an empty batch as one). A request refused for another reason after the count (for example an invalid envelope) rolls back with its transaction and is not counted; the anonymous per-address limits still apply.
- Raw UPDATEs (TOTP claim, QR take): updated_by is now set (Gate 4 review fix O8; CSE-A-4 closed).
- Azure Key Vault and storage reachable on public endpoints (access still needs RBAC or the account key); private endpoints, NSGs and turning off the Front Door default domain are a hardening follow-on (CSE-D-5, CSE-D-10).
- Backups container without time-based immutability (CSE-C-5). The S3 5 GB single PUT limit is resolved: backup objects over 100 MiB go multipart (review fix round 2, C; CSE-C-4 closed); live proof against real S3 owed.
- The egress scan of the API Debug output still lists the pre-existing Microsoft.OpenApi strings and the uqr licence row (trunk).
- E2E dirty-forms-ux1 M2 draws its calendar exception date from 27 values, so running it twice on the same database can pick a date that already has an exception and fail (seen once in the Run 18 Gate 4 userLink loop; never on a fresh database). Suggested fix: choose a date the site's calendar does not hold yet. Test tooling only (F2023).
### Run 18 Gate 4: carried from the final delta review on ec6190e9 (review-round cap reached; record only, F2038)
- Cloud-provider backup (scripts/ops/backup.sh with AzureBlob or S3): files-archive reads the file rows after pg_dump, so a file uploaded during the dump is in the archive but not in the dumped database, and files-restore refuses that entry as "no file row". Workaround: take the backup in a quiet window. Suggested fix: archive the key list from the dump's snapshot, or warn instead of refusing.
- Cloud-provider restore.sh and backup.sh with --from or --dir outside WW_BACKUP_DIR: the in_backup_dir check runs in a subshell, so the path refusal does not stop the run; a restore replaces the database at step 4 and then the files step fails. Workaround: keep backups under WW_BACKUP_DIR. Suggested fix: resolve and check tools_path once at the top level before any step.
- bootstrap-managed on a rerun needs CREATEDB for ALTER ROLE ... NOCREATEDB on PostgreSQL 16 and later, even without --create-database. Workaround: run it with the managed administrator (it holds CREATEDB). Suggested fix: alter only the attributes that differ.
- restore.sh step 6 in cloud-provider mode logs the number of tar entries, not the number of files written (files-restore prints the written and skipped counts on its own line).
- deploy/azure/install.ps1 NewPassword picks characters with a modulo of random bytes (a slight bias over a 57-character alphabet; 32 characters keep ample strength). Suggested fix: RandomNumberGenerator.GetInt32.
- Operator console sign-in (carried from code review pass 3, nit): the TOTP step is claimed before the session is issued, so if issuing the session fails the same code is refused on a retry for up to 30 s (the next code works). Suggested fix: claim and issue in one transaction.
- Local file store restore (scripts/ops/restore.sh, Local provider) copies the archived files folder back as it is, so content cleared by retention after that backup comes back on disk (the row still says cleared and the product never serves it). Pre-existing (trunk), found by the Run 18 code review; the cloud path (files-restore) refuses it. Suggested fix: restore.sh removes the cleared keys after the copy.
