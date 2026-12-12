# Scaling Wrenchwell: vertical, horizontal, and what each API copy holds

**For:** whoever runs Wrenchwell for a licensee and needs more capacity. **Run 18 (E1c, E3).** The cloud kits (`deploy/azure`, `deploy/aws`) follow this page. Nothing here was measured on a cloud: the numbers in section 4 are the Run 17 single-machine budgets (docs/release/performance-budgets.md), a starting point, not a promise.

## 1. The short answer

- **Vertical first.** A bigger API host, a bigger Worker host or a bigger database instance needs no change to Wrenchwell. Start there.
- **Horizontal: several copies of the API host behind a load balancer, one database.** Supported from Run 18 with the conditions in section 3: every copy and the Worker share one Data Protection key ring and one file store, and the request limits are per copy (section 3.3).
- **One Worker.** Run one Worker. A second Worker is safe (job claims are database locks) but brings nothing except duplicate scheduling work.
- **Then the database is the limit:** a bigger instance first. Read replicas are not used by the product today (every request reads and writes the primary under row level security); BI read access (docs/runbooks/bi-readonly.md) may point at a replica.

## 2. Audit: state held in one API process (E1c, Run 18 R1)

Verdicts: **shared** = already kept in the database, every copy sees the same; **safe** = per copy by design, harmless with several copies; **condition** = works with several copies only when the deployment shares it; **fixed** = changed in Run 18 so it works with several copies; **per copy** = a limit that each copy counts on its own (section 3.3).

| # | Item | Where (backend/src) | Holds | Verdict |
|---|---|---|---|---|
| 1 | Sign-in sessions (staff, operator, mobile) | Modules.Identity/MfaAndSessions.cs; OperatorAuth.cs; MobileAuth.cs | opaque cookie or token; its hash is looked up in app.session, platform.operator_session, the mobile token tables | shared |
| 2 | Sign-out, revocation, idle timeout | MfaAndSessions.cs (EndAllAsync, sliding update) | database writes | shared |
| 3 | Invitations, password reset, recovery codes, operator one-time rows | invitation, password_reset_request, recovery_code tables; Identity/OneTimeCodes.cs | hashed tokens in rows | shared |
| 4 | Failed sign-in counters and account lockout | SignInService.cs (FailedAttempts, LockedUntil) | database columns | shared |
| 5 | TOTP "one code once" (staff and operator console) | SignInService.cs, Platform/OperatorAuthService.cs (factor last_used_at) | database column | **fixed** (FX18-5): the step is claimed by one conditional update, so two copies never both accept a code and the loser gets the normal refused-code answer |
| 6 | SAML assertion replay, client idempotency keys | app.saml_assertion_seen; app.idempotency_key | database rows | shared |
| 7 | Signature step-up window and signing throttle | SignatureStepUp.cs (session row); SignatureService.cs (audit count, advisory lock) | database | shared |
| 8 | Job claims and job locks | OutboxDelivery.cs, PushDispatchJob.cs (FOR UPDATE SKIP LOCKED); OrganizationJobs.cs (row version); PmGenerator.cs and about 50 other pg_advisory_xact_lock sites | database locks | shared |
| 9 | Nightly records job start | Hosting/OrganizationJobs.cs RunNightlyIfDueAsync | check then insert | **fixed** (FX18-4): one start per organization and day under an advisory lock |
| 10 | Intake link QR token (shown once after create or rotate) | Modules.Work/IntakeLinkService.cs (IntakeQrOnce) | was: the plain token in process memory until GET /qr | **fixed** (FX18-2): sealed with the key ring in app.intake_link_qr_once for 10 minutes, taken once by any copy |
| 11 | Mobile quarantine per-device envelope window | Modules.Mobile/MobileQuarantineService.cs | was: a static per-process counter | **fixed** (FX18-3; Gate 4 review fix O3, M295): a per-device counter row shared by every copy; every received envelope counts (replays and an empty batch too) |
| 12 | Data Protection key ring | Hosting/WrenchwellServices.cs (PersistKeysToFileSystem, Db KeyPath); Hosting/KeyRingProtection.cs | key files under WW_DataProtection__KeyPath | **condition**: one folder shared by every API copy, the Worker and the tools (compose: the dpkeys volume; Azure: an Azure Files share; AWS: an EFS access point), protected with the same certificate (C-15) in the compose installation; the cloud kits do not wire the certificate yet (F2002, known issues): their share or EFS is platform-encrypted. It protects the second-factor step tickets, single sign-on state, passkey challenges, intake form tokens, the QR token of item 10 and the encrypted secret columns; a copy with another ring cannot read them |
| 13 | Offline-grant signing key | Modules.Identity/OfflineGrantSigner.cs | a sealed key file beside the key ring | condition (same shared folder); written with create-new so two starting copies agree on one key |
| 14 | Stored files | Modules.Files/FileService.cs (IFileStore) | file bytes | condition: one store for all copies: the shared files volume, or (Run 18 R2) Azure Blob or S3 |
| 15 | CSRF protection | Api/Infrastructure/Pipeline.cs | double-submit cookie plus Origin check | safe (stateless) |
| 16 | Request limits: anonymous and organization windows, credential routes, SAML ACS, bulk signature verify | Api/Infrastructure/RequestLimits.cs | in-process fixed windows | **per copy** (section 3.3) |
| 17 | Public intake windows (per address, per link) | RequestLimits.cs IntakeWindows | in-process counters | **per copy** (section 3.3) |
| 18 | Badge PIN failures per device and per address | Modules.Identity/BadgeService.cs BadgeAttemptLimiter | in-process lists | **per copy**; the per-badge lockout in app.badge_token is shared |
| 19 | Cached limit values | RequestLimits.cs RequestLimitCache, IntakeLimitCache | rule values for one window or one minute | safe (a changed value reaches every copy within that time) |
| 20 | Fixed lookups filled at start | DeleteGuard.cs, Rules/RulesService.cs PackRegistry, Retention/PackRecordIntakeRoutes.cs, Identity/PerformerQualificationStamper.cs, Scheduling/PmRules.cs | read-only after start | safe |
| 21 | Hour-clock job throttle | Hosting/HourClockJobs.cs LastRun | last run per organization (Worker only) | safe: the sweep is idempotent |
| 22 | Push provider record | Modules.Notifications/FakePushProvider.cs | sent pushes (test provider) | safe: delivery claims are in the database |
| 23 | Background work in the API | Api/Program.cs | start-up checks only; no job loop, no migration, no seed at start | safe |
| 24 | Diagnostic bundle log tail | Modules.Operations/AboutAndDiagnostics.cs | the log file of the copy that answers | safe (minor: the tail comes from one copy) |
| 25 | Server-sent events, SignalR, websockets, in-memory caches, temporary files | none in the product | - | none present |

Proven by tests: two API hosts on one database (Run18RoundR1IntakeQrTests, Run18RoundR1PerCopyStateTests; Run 18 R1): a session signed in on one copy is used on the other; the second factor completes on the other copy; the intake QR is taken once by either copy; the same TOTP code at the same moment is accepted once; two concurrent nightly starts make one job.

## 3. Running several API copies

### 3.1 Conditions
1. One database for all copies and the Worker.
2. One key ring folder (section 2 item 12) and one file store (item 14).
3. The first start runs ONE API copy; scale out after it answers /healthz (the first copy creates the key ring; two copies starting on an empty folder could each create a key).
4. The load balancer forwards the client address in X-Forwarded-For and the API trusts only the balancer's addresses (WW_Web__TrustedProxies).
5. No session affinity is needed.

### 3.2 What a copy does not need
No local disk state (beyond the shared folders above), no warm-up, no leader election.

### 3.3 Request limits are per copy
The limits of items 16 to 18 are counted by each copy. Behind a balancer that spreads requests, a client can reach up to N times a limit with N copies. The settings in env.example are therefore per copy; the cloud kits set each per-address limit (WW_Web__AnonymousRequestsPerWindow, WW_Web__AuthRequestsPerWindow) to the intended total divided by the maximum number of copies, rounded up. The public intake and signature verify limits come from rule data (requests.intake, per link and per organization): with N copies, lower them in the rule screens if the total matters. The durable limits are unchanged and shared: account lockout after failed sign-ins, the per-badge lockout, the TOTP one-code-once rule.

## 4. Vertical scaling (one bigger machine or service tier)
Start here: it needs no change to Wrenchwell.
- **API host:** more CPU and memory for the one API copy (compose: a bigger host; Azure: the API container's cpu/memory in deploy/azure/modules/containerapps.bicep; AWS: the API task's cpu/memory in deploy/aws/ecs.tf).
- **Worker:** more CPU when background jobs (reminders, PM generation, report schedules, exports) fall behind; the Worker stays one copy.
- **Database:** a bigger PostgreSQL instance (Azure: postgresSkuName / postgresSkuTier; AWS: db_instance_class) and faster storage. The database is shared by everything, so it is usually the first thing to grow.

## 5. Horizontal scaling (several API copies)
- Copies of the API host behind a load balancer, one database, one Worker (section 3 lists the conditions: shared key ring, shared file store, per-copy request limits).
- The cloud kits do this already: Azure Container Apps scales the API between apiMinReplicas and apiMaxReplicas on concurrent requests; AWS ECS scales the API tasks between api_min_count and api_max_count on CPU. Both divide the request limits by the maximum number of copies (F1954) and trust the client address only from their own load balancer network (F1997).
- **Then the database is the limit.** More API copies only help while PostgreSQL has headroom (connections, CPU, I/O). Each API copy opens up to Db:MaxPoolSize (default 50) connections; keep copies x pool size well under the server's max_connections. Grow the database instance first. **Read replicas** are not used by the product today (every request reads and writes the primary under row level security); a replica can serve BI read access (docs/runbooks/bi-readonly.md) or reporting tools pointed at it.

## 6. Starting numbers (from the Run 17 performance budgets)
The measured numbers below are from docs/release/performance-budgets.md (Run 17 R4, 2026-12-07): **one machine, one user, a Debug API build, PostgreSQL 18 in a container**. They are a starting point for sizing, not a capacity claim: no concurrency or load test was run.

| Measure | Budget | Measured (p95) |
|---|---|---|
| List and screen API calls (work orders, parts, assets, ledger, catalog) | 500 ms | 16.2 ms to 57.3 ms |
| Report runs and live KPI figures (RW-PT-01, RW-WO-01, inv.stock_value) | 1,000 ms | 40.1 ms to 247.8 ms |
| Page load of a main screen | 2,500 ms (3,000 ms for report and KPI screens) | within budget on all 10 measured screens |
| Initial web bundle | 600 kB | 580.21 kB (Run 17); 580.33 kB (Run 18 R2) |

**Suggested first sizes (to be confirmed by your own measurements):** one API copy of 1 vCPU and 2 GB, one Worker of 0.5 vCPU and 1 GB, and a general-purpose database of 2 vCPUs for a single site; add API copies when the API's CPU stays above about 60 % and the database still has headroom. Re-measure with scripts/perf (docs/runbooks/performance-baseline.md) on your own installation before and after a change.
