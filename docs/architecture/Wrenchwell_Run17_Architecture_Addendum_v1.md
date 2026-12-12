# Wrenchwell Run 17 - Architecture Addendum v1 (1.0 acceptance: test reliability, carried findings, mobile, security baseline, performance, release record)

**Verified against:** main 6507b61f (code), 2026-12-10, written after the run from the code and the run's registers; how checked: each fact below was re-read in the named file and line on the Run 19 head (code identical to main 6507b61f), migrations were read from `platform.__ef_migrations_history` of the Run 19 database (read-only SELECT), and the run records were read as committed.
**Status:** history record written in Run 19; the current description is the v3 set ([reading order](README.md)).

Run 17 (branch `feature/20261206-wrenchwell-run17`, merged as 4c498ee7 on 2026-12-08, base a0c78fe7) was the 1.0 acceptance run with **no new features** ([run17-rounds.md](../requirements/run17-rounds.md)). It hardened what existed. This addendum lists only what Run 17 changed in the architecture, each fact short, with a link to where the v3 set carries it now. It does not repeat the v3 text. Requirement rows FX17-1 to FX17-29 are in [run17-requirement-notes.md](../requirements/run17-requirement-notes.md); forks F1900 to F1951 are in [run17-decision-register.md](../requirements/run17-decision-register.md).

## 1. What changed in the architecture

### 1.1 Data layer
| # | Fact (as built) | Code | v3 carries it |
|---|---|---|---|
| D1 | **One migration only: M293** (`20261206000293_M293_AuditPartitionCoveredMonthSkip`). `audit.ensure_partitions` also skips a month whose first instant an existing partition already covers. No table added or changed. | `backend/src/Wrenchwell.Data/Migrations/Sql/M293_AuditPartitionCoveredMonthSkip.sql:1-5` | [PDM v3, migrations](Wrenchwell_PDM_v3.html#migrations-how); [TA v3 ch. 9 Audit chain](Wrenchwell_Technical_Architecture_v3.html#s9); [data dictionary M293 row](../data-dictionary/migrations.md) |
| D2 | No new table (F1907). The stock value KPI text of existing organizations is corrected by a tenant upgrade step that drafts the next definition version for two-person approval; approved text is never updated in place (F1905, FX17-14). New audit event `reporting.kpi.definition_note_corrected`. | `backend/src/Wrenchwell.Modules.Reporting.Contracts/ReportingContracts.cs:18` | [LDM v3 section 6](Wrenchwell_Logical_Data_Model_v3.md); [PA v3 7.13 Calculation integrity](Wrenchwell_Product_Architecture_v3.html#sec-calc) |
| D3 | Carried Run 16 FIFO findings fixed inside the existing ledger code (OR53, OR55, OR56, OR58, OR61 to OR64; FX17-10 to FX17-17). No schema change. | see FX17 entries | [LDM v3 3.x stock domain and section 6](Wrenchwell_Logical_Data_Model_v3.md); [Run 16 addendum](Wrenchwell_Run16_Architecture_Addendum_v1.md) |

### 1.2 Audit and operator tools
| # | Fact | Code | v3 |
|---|---|---|---|
| A1 | New Tools verb `audit-repartition-default` (FX17-20, F1912): in one owner transaction it DETACHes the default audit partition, creates and secures a fresh default, and ATTACHes the detached table as its month's partition. Rows are never moved or rewritten and no append-only guard is lifted (F1906). Dry run unless `--apply`. Exit 3 when the chains do not verify after the move (G4-1); exit 4 when an organization's move record cannot be written (CR2-5). One `audit.default_repartitioned` event per moved organization (G4-2). | `backend/src/Wrenchwell.Data/Setup/AuditDefaultRepartition.cs:22-28,40`; `backend/src/Wrenchwell.Tools/Program.cs:84-125` | [TA v3 ch. 9](Wrenchwell_Technical_Architecture_v3.html#s9) and [18.2 Tools verbs](Wrenchwell_Technical_Architecture_v3.html#s18); [PA v3 7.5](Wrenchwell_Product_Architecture_v3.html#sec-audit) |

### 1.3 Security baseline (R4 review, `docs/release/security-review-1.0.md`)
| # | Fact | Code | v3 |
|---|---|---|---|
| S1 | Every `/api` answer gets `Cache-Control: no-store` unless the endpoint sets its own, plus `X-Content-Type-Options: nosniff` (Stage 7 headers check H1). | `backend/src/Wrenchwell.Api/Program.cs:30-40` | [TA v3 22.4](Wrenchwell_Technical_Architecture_v3.html#s22) |
| S2 | The local static server sends the same security headers as the edge, read from the `(security-headers)` snippet of `deploy/Caddyfile` (one source; H2). | `scripts/serve-static.mjs:21-27` | [TA v3 ch. 18](Wrenchwell_Technical_Architecture_v3.html#s18) |
| S3 | Badge sign-in limits, in memory per copy: a bucket per device; a device-less request gets its own device bucket; a per-address bucket at 5 x the device threshold (`AddressFactor = 5`) that no success clears (F1946, F1948); the badge routes count in their own window `Web:BadgeRequestsPerWindow`, default 120 (FR-1, F1949). | `backend/src/Wrenchwell.Modules.Identity/BadgeService.cs:102,256`; `backend/src/Wrenchwell.Api/Infrastructure/RequestLimits.cs:81-85` | [PA v3 7.9 Identity](Wrenchwell_Product_Architecture_v3.html#sec-identity); [TA v3 ch. 12](Wrenchwell_Technical_Architecture_v3.html#s12) |
| S4 | Tenant export leaves out every `*_token_hash` and `*_protected` column (S17-14). On import, a webhook subscription without its secret arrives revoked, by the system actor (F1937 as amended by G4-4), and a request contact without a token hash loses that token's expiry. | `backend/src/Wrenchwell.Modules.Exports/ExportService.cs:49-55`; `backend/src/Wrenchwell.Tools/TenantImport.cs:235-247` | [PA v3 7.7 Export](Wrenchwell_Product_Architecture_v3.html#sec-export); [TA v3 13.2](Wrenchwell_Technical_Architecture_v3.html#s13) |
| S5 | Mail: the organization's own SMTP server through MailKit was already built (Run 1 R3n, 2026-10-30) and is opt-in. Run 17 restricted it: in the hosted edition the host may not be loopback, private or link-local, and every connection failure gives one generic reason (S17-3). | `backend/src/Wrenchwell.Modules.Notifications/MailSettingsService.cs:42,90`; `MailTransport.cs` (MailKitTransport); `backend/src/Wrenchwell.Hosting/NotificationsRegistration.cs:21` | [TA v3 ch. 12](Wrenchwell_Technical_Architecture_v3.html#s12) and [ch. 21 Egress](Wrenchwell_Technical_Architecture_v3.html#s21); [PA v3 7.12](Wrenchwell_Product_Architecture_v3.html#sec-external) |
| S6 | Background jobs log the error type, not the message (S17-19), for the steps changed in Run 17 only (see RF19-29). | `backend/src/Wrenchwell.Hosting/NotificationsRegistration.cs:76` | [TA v3 22.1](Wrenchwell_Technical_Architecture_v3.html#s22) |
| S7 | `seed-dev` and `seed-perf` refuse a database name that does not start with `wrenchwell_` or has no `dev` or `run<n>[letter]` segment, and any name with a `prod`, `production`, `shared` or `live` segment (S17-20). | `backend/src/Wrenchwell.Tools/DevSeedGuard.cs:12-18` | [TA v3 18.2](Wrenchwell_Technical_Architecture_v3.html#s18) |
| S8 | Training details and the offline all-sites fallback use only the actor's own grants (`OwnSitesFor`); a delegated grant does not count (F1932). | `backend/src/Wrenchwell.Api/Infrastructure/Pipeline.cs:543`; `backend/src/Wrenchwell.Modules.Access.Contracts/AccessContracts.cs:344,370` | [TA v3 8.1](Wrenchwell_Technical_Architecture_v3.html#s8) |
| S9 | A DVIR defect photo must be the caller's own upload, attached to nothing and not held (S17-16, F1939); once accepted it is attached to the DVIR pack record (FR-5). | `backend/src/Wrenchwell.Modules.Retention/FleetDriverService.cs:764-765,773-793` | [TA v3 ch. 14 File store](Wrenchwell_Technical_Architecture_v3.html#s14) |
| S10 | Report schedule, KPI alert and executive summary forms search people for recipients; before, only the first 50 names could be chosen (F1934). Frontend source not re-read in Run 19. | see F1934 | [TA v3 ch. 16](Wrenchwell_Technical_Architecture_v3.html#s16) |

### 1.4 Mobile (R3)
| # | Fact | Code | v3 |
|---|---|---|---|
| M1 | The server address is fixed at build time (`EXPO_PUBLIC_API_BASE`); a release build without it shows `ServerAddressMissingMessage` and sends nothing; the `127.0.0.1:5422` fallback is for development builds only; no runtime address field (F1910, F1926). | `mobile/src/auth/session.ts:60,148-154` | [PA v3 ch. 8](Wrenchwell_Product_Architecture_v3.html#mobile); [TA v3 ch. 15](Wrenchwell_Technical_Architecture_v3.html#s15); [mobile-build.md](../install/mobile-build.md) |
| M2 | App id stays `com.wrenchwell.technician.dev`; each adopter sets its own. | `mobile/app.json:11,15` | [mobile-build.md](../install/mobile-build.md) |
| M3 | `mobile/LICENSE` names the Functional Source License and points to a root LICENSE; the Expo template MIT text is kept in `mobile/THIRD_PARTY_NOTICES.md`. The repository has no root LICENSE (owed, F1924). | `mobile/LICENSE`; `mobile/THIRD_PARTY_NOTICES.md`; no `LICENSE` at the root | [TA v3 ch. 23](Wrenchwell_Technical_Architecture_v3.html#s23) |
| M4 | Push: the shipped server registers only the fake provider; everything else works without push (FX17-22). | `backend/src/Wrenchwell.Hosting/NotificationsRegistration.cs` | [PA v3 ch. 9](Wrenchwell_Product_Architecture_v3.html#integ) |
| M5 | Verified by automated tests, simulators and the web target only; no real device, no store publishing. Adopter checklist: [mobile-verification-checklist.md](../install/mobile-verification-checklist.md). | n/a | [Release notes section 6](../release/Wrenchwell_1.0_ReleaseNotes.md) |

### 1.5 Performance (R4-E)
Measured on a generated organization (5,000 assets, 25,000 parts, 2,000 work orders, 100 devices) against a **Debug** API: slowest API call p95 248 ms (live stock value, budget 1,000 ms); 10 main screens ready within p95 742 ms; initial web bundle 580.21 kB of 600 kB; **no index added** (F1942). Detail: [performance-budgets.md](../release/performance-budgets.md). v3: [TA v3 ch. 20 Scaling](Wrenchwell_Technical_Architecture_v3.html#s20).

### 1.6 Version and release record
The release documents say 1.0, but `backend/Directory.Build.props:10` is `<Version>0.2.0</Version>` and `backend/src/Wrenchwell.Api/release-record.json:2-4` says version 0.2.0, released 2026-11-29, build run15; `/about` reads the assembly version. v3 states 0.2.0 as the code value ([TA v3 ch. 1 Status facts](Wrenchwell_Technical_Architecture_v3.html#s1)); finding RF19-6.

### 1.7 Release documents written in Run 17
[Wrenchwell_1.0_ReleaseNotes.md](../release/Wrenchwell_1.0_ReleaseNotes.md), [Wrenchwell_1.0_Acceptance.md](../release/Wrenchwell_1.0_Acceptance.md), [known-issues.md](../release/known-issues.md), [security-review-1.0.md](../release/security-review-1.0.md) (22 findings S17-1 to S17-22), [performance-budgets.md](../release/performance-budgets.md), [review-packets/](../release/review-packets/) (87 owed human items, all unverified). Open at the end of the run: the pack/FIFO scope ruling (are the packs and FIFO costing named part of 1.0) and the root LICENSE.

## 2. Decisions (from the Run 17 register)
| Id | Decision | Where v3 carries it |
|---|---|---|
| F1901 (RS identity) | E2E one-time-code wait removed by stored signed-in state; no test-mode sign-in path in the product | [TA v3 ch. 24](Wrenchwell_Technical_Architecture_v3.html#s24) |
| F1905 (RS KPI) | Corrected stock value definition drafted for two-person approval; approved text never updated | [PA v3 7.13](Wrenchwell_Product_Architecture_v3.html#sec-calc) |
| F1906 (RS audit), F1912 | Audit guards never lifted; default-partition rows attached, not moved | [TA v3 ch. 9](Wrenchwell_Technical_Architecture_v3.html#s9) |
| F1907 | No new table in Run 17 | [PDM v3](Wrenchwell_PDM_v3.html#migrations-how) |
| F1910, F1926 (RS identity) | Mobile server address per adopter build; no release localhost fallback | [TA v3 ch. 15](Wrenchwell_Technical_Architecture_v3.html#s15) |
| F1911, F1924 (RS licence) | mobile/LICENSE points to the FSL; Expo MIT kept as third-party notice; root LICENSE owed | [TA v3 ch. 23](Wrenchwell_Technical_Architecture_v3.html#s23) |
| F1913 | MOB-13 and MOB-16 (Should) out of 1.0, listed for 1.1 | [TA v3 ch. 25](Wrenchwell_Technical_Architecture_v3.html#s25) |
| F1932 (RS privacy) | Training details need the actor's own grants | [TA v3 8.1](Wrenchwell_Technical_Architecture_v3.html#s8) |
| F1937 (with G4-4) | Export leaves out token hashes and protected secrets; import revokes webhook subscriptions without a secret | [PA v3 7.7](Wrenchwell_Product_Architecture_v3.html#sec-export) |
| F1940 | Carried with reasons: S17-5 (legal hold covers only the held row), S17-6 (audit time from the host clock), S17-9 (locked account told apart from unknown email), S17-15, S17-17 | [PA v3 ch. 13](Wrenchwell_Product_Architecture_v3.html#rulings); [security-review-1.0.md section 4](../release/security-review-1.0.md) |
| F1942 | Performance measured; no index added | [TA v3 ch. 20](Wrenchwell_Technical_Architecture_v3.html#s20) |
| F1946, F1948, F1949 (RS identity) | Badge: device buckets, 5 x address bucket no success clears, own route window; wrong PINs count toward the address bucket | [PA v3 7.9](Wrenchwell_Product_Architecture_v3.html#sec-identity) |
| F1950, F1951 | `no-store` kept; the E2E harness drains no-store fetches (test tooling only) | [TA v3 22.4](Wrenchwell_Technical_Architecture_v3.html#s22) |

## 3. Findings recorded in Run 19 that concern Run 17 work
From [run19-drift-record.md](run19-drift-record.md) sections 2 and 3: **RF19-6** (version 0.2.0 vs 1.0), **RF19-14** (mobile/README.md still the starter text), **RF19-15 / RS19-8** (push settings accept real providers but only the fake sends), **RF19-19** (no root LICENSE, owed since Run 17), **RF19-29 / RS19-23** (S17-19 applied only to some Worker steps), **RF19-30 / RS19-24** (the open S17-5 legal-hold scope), **RS19-16** (egress: opt-in SMTP since Run 1, restricted in Run 17). Not verified in Run 19: the people search in each recipient picker and the S17-22 LIKE escape in every file (frontend source not opened).

## Sources
| Fact | Command or file |
|---|---|
| Run 17 has one migration, M293, dated 20261206 | `SELECT substr("MigrationId",1,8), count(*), min(...), max(...) FROM platform.__ef_migrations_history WHERE "MigrationId" LIKE '202612%' GROUP BY 1` (excerpt: 20261204: M284-M292, 9 rows; 20261206: M293, 1 row; 20261208: M294; 20261209: M295); `docs/data-dictionary/migrations.md` M293 row; release notes section 8 |
| Merge 4c498ee7, base a0c78fe7, dates | `git log --merges 6507b61f` |
| FX17-1 to FX17-29, F1900 to F1951 | `docs/requirements/run17-requirement-notes.md`; `docs/requirements/run17-decision-register.md` |
| Exit codes 3 and 4, `--apply` | `backend/src/Wrenchwell.Tools/Program.cs:84-125` |
| AddressFactor 5; window default 120 | `BadgeService.cs:102`; `RequestLimits.cs:85` |
| MailKit transport since 2026-10-30 | `git log -- backend/src/Wrenchwell.Modules.Notifications/MailTransport.cs` (5eb8687f R3n; 10fba22a Run 17 R4) |
| 22 findings, 87 owed items | `docs/release/Wrenchwell_1.0_ReleaseNotes.md` sections 4 and 7 |
| p95 248 ms, 742 ms, 580.21 kB, Debug API, data volume | `docs/release/performance-budgets.md:27,96,114`; register F1942 |
| Version 0.2.0, build run15 | `backend/Directory.Build.props:10`; `backend/src/Wrenchwell.Api/release-record.json:2-4` |
| No root LICENSE | `ls LICENSE*` at the repository root (not found) |
| RF19 and RS19 ids | `docs/architecture/run19-drift-record.md` sections 2 and 3 |
