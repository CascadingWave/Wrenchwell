---
id: RPT-06
title: "No tier gating: unlimited saved reports, dashboards, history and exports for every tenant"
module: "Reporting and KPIs (RPT) - packaging and limits"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R1 (1bb6b03, 113cd34) and R3 (ee20b36, R3b commit): the remaining ACs (dashboards, saved and shared reports, exports and their caps, as-of on dashboards) built and green. Disposition: resolved, integration and E2E verified."
progress: "Run 6 R1 built (commits 1bb6b03 and the R1b commit): R1 scope green; the acceptance items that depend on later rounds (dashboards, R2 calculators, exports) stay open and are listed in dev_status.md R1 section."
source: "Business_Requirements/cmms-business-requirements-G-reporting-and-kpis.md RPT-06 (G:16), cmms-phase-assignment.md:242, decision DEC P2; Runs/Run6/work/grounding_B.md RPT-06, section 6 item 7; grounding_A.md sections 2.2, 2.4, 3.5; Addendum Run 6 D2, D13, D21, RS5, RS9"
parent: "RPT-06 (Module G). Round R1. A policy plus a structural guard; it adds no screen."
decisions: ["Addendum D2", "Addendum D13", "Addendum D21", "RS5", "RS9"]
owner-overlap: "RPT-05 (access still applies), RPT-23 and PLT-31 (export cap and streaming), RPT-02/19/22 (saved reports, dashboards), RPT-03 (schedules), RPT-07 (snapshot history), RPT-16 (pack reports, not S5), PLT-29 (API rate limits)"
screens: []
components: ["ReportingPolicy (structural guard)", "NoTierGatingTests", "reporting.export max_rows rule data", "docs/api and docs/reporting policy note"]
---

# RPT-06 - No tier gating

## Requirement

Source text (Module G, Must, DEC P2): no tier gating; saved reports, dashboards, history and exports are unlimited. The competitive note in the requirement is that competitors gate these at every plan level; Wrenchwell does not.

**Policy (Addendum D2).** No pack flag, plan, edition or licence tier hides, limits or degrades a report, a KPI, a dashboard, a saved report, a schedule, the history or an export. Every tenant receives the same catalog and the same capabilities; what differs between people is ONLY what their own permissions and sites allow (RPT-05: necessary, not sufficient). The `reports` area carries no pack condition: the seeded `pack` and `switchable_packs` keys of `system-seed.json` are never consulted by Reporting code.

**What "unlimited" means, and the bounded exceptions (stated, so the claim is honest).**
1. Counts: there is NO limit on the number of saved reports, dashboards, tiles, schedules, targets or KPI versions per organization, and no new `LimitKinds` entry is added for them (the existing tenant limits in `Wrenchwell.Modules.Operations/TenantLimits.cs`, `RequestsPerPeriod`, `FileStorageBytes`, `ConcurrentJobs`, are platform capacity limits, not feature gates, and are unchanged). The Addendum volume assumptions (200 saved reports, 50 dashboards, 100 schedules per tenant) are sizing inputs, never caps; the screens page their lists (`SharedKernel/Paging.cs`).
2. History: KPI snapshots, KPI versions, targets, saved reports and dashboards are RETAINED with no purge and no look-back limit (Addendum D21, RS9; the delivery log is operational: 400 days; webhook events 90 days, not S5 history). A trend may show up to 60 periods per request (page size), never fewer data than exists.
3. Exports: the one bounded exception. The row cap is a TECHNICAL safety limit applied equally to every tenant: rule data `reporting.export` `max_rows`, default 50 000 (to confirm, RS5, K253 stands), answered 422 `export_too_large` before the first byte with the row count and the cap in the body and a message telling the user to narrow the filters or use the paged API (never silent truncation). The streaming writer removes the memory risk (D13); exports above 10 000 rows run as a background job delivered to the requester only. An organization may raise its own cap by an organization rule version, drafted and approved by different people (existing rule data flow, `Config` approval), audited; the product sets no hidden lower number for any tenant. The BR phrase "unlimited exports" is met as "no per-plan or per-month export quota and no count of exports"; the per-job row cap is documented in `docs/reporting` and on the export dialog.
4. Rate: API calls keep the per-organization and per-client rate limits (`Api/Infrastructure/RequestLimits.cs`), the same for every tenant; a 429 is a capacity answer with Retry-After, not a plan answer.

**"Not set up" is not gating.** A report or tile whose source module is not installed or has no data (for example the permit log of the Safety pack, legal-hold lists of Module K, RPT-15) is LISTED and says "Not set up: <what is missing>" with a link to the owner screen where one exists; it is never hidden by pack or plan and never shows zero.

**Structural guard (NET-NEW).** A structural test (`NoTierGatingTests`, pattern of `NoEgressAndNoLicenceTests`, `backend/tests/Wrenchwell.Tests.Structural/NoEgressAndNoLicenceTests.cs:39-47`) scans the Reporting project and contracts for tier tokens (plan, tier, edition, entitlement, subscription level, pack-flag reads, `switchable_packs`), for any new `LimitKinds` member tied to reporting, and for numeric caps on saved-item counts; it carries a failing control (a planted violation file must fail the scan). The data in `reporting.export max_rows` is the one allowed cap and is read only through `RuleLookup`.

**REUSE (confirmed paths):** `RuleLookup` and the rule data flow, `inventory.export` `max_rows` and `InventoryExportCap` (the Run 5 cap pattern, `Inventory/InventoryExports.cs:35`), `Paging.cs`, `RequestLimits.cs`, `NoEgressAndNoLicenceTests` as the guard template. **NET-NEW (not found by tier, plan, edition, entitlement in `backend/src`):** the guard, the `reporting.export` rule set (seed entry), the documentation page.

**Permissions and audit.** No permission of its own. Raising a cap is an organization rule change with the existing approval and audit; no new event name (D21 list unchanged).

## SME lens notes

AI persona lenses, not experts; no commercial advice. Tags: [V] read, [SME], [INF], [U].
- Raymond Guidry [SME]: reports he needs must not depend on which plan the plant bought; what he cannot see should be a permission, never a price list [INF].
- Priya Nair [SME]: a single honest cap with a documented reason beats a silent truncation; the cap is the same for every tenant [V grounding_B RPT-06 gap].
- Marcus Delacroix [SME]: saved reports pile up; paging and search matter more than a limit [INF].
- The 50 000 default and the document wording of "unlimited exports" are orchestrator defaults to confirm (RS5) [U].

## Acceptance

### RPT-06-AC1: Same catalog for every tenant
- **Given** two tenants, one provisioned with no optional packs and one with every switchable pack, and an administrator in each
- **When** each opens the report catalog and KPI library
- **Then** both list the same standard reports and KPIs, pack-dependent reports show "Not set up" where their data is missing, and no report is hidden by pack, plan or licence

### RPT-06-AC2: No count limit on saved items
- **Given** an organization with 250 saved reports, 60 dashboards and 120 schedules created by script
- **When** a user creates the 251st saved report, the 61st dashboard and the 121st schedule
- **Then** each is created (200 and 201 as the routes answer), no limit error exists in any route, and the lists page and search normally

### RPT-06-AC3: History has no look-back limit
- **Given** snapshots, versions and targets older than 24 months and a retention purge run
- **When** a user opens a 36-month trend and the purge job runs
- **Then** all periods that exist are shown (60 periods per page), none is purged (record types retained), and no "history limited by plan" message exists

### RPT-06-AC4: Export cap is equal, documented and never silent (negative)
- **Given** an export of 50 000 rows and one of 50 001 rows for two different tenants on default rules
- **When** each is requested by a user with reports.export and the source verb
- **Then** the first streams complete, the second answers 422 `export_too_large` before the first byte with `rows: 50001` and `max_rows: 50000` and a text telling the user to narrow filters or use the paged API, no partial file is returned, and one `reporting.export.created` event is written only for the successful export

### RPT-06-AC5: Raising the cap needs two people
- **Given** an organization rule version raising `reporting.export` `max_rows` to 100 000 drafted by administrator A
- **When** A tries to approve it, then administrator B approves it
- **Then** A is refused (403), B's approval takes effect on its date and is audited with old and new value, and exports up to 100 000 rows then succeed for that organization only

### RPT-06-AC6: Structural guard with a failing control
- **Given** the Reporting project and a planted violation file in the test fixture that reads `switchable_packs` and adds a saved-report count check
- **When** `NoTierGatingTests` runs on the real source and on the planted file
- **Then** the real source passes, the planted file fails the scan, and the test names the offending tokens

### RPT-06-AC7: Permissions still apply (regression)
- **Given** a user with reports.view but without the source verb of a report in a tenant that has every pack
- **When** the user opens that report
- **Then** it is absent from the catalog and refused with 403 on a direct call: removing the tier gate did not remove the permission gate (RPT-05)

### RPT-06-AC8: Rate limits are not plan limits
- **Given** two tenants and the same burst of API report reads
- **When** the per-organization limit is reached in each
- **Then** each gets 429 with Retry-After under the same rule values, no response mentions a plan, and other tenants are unaffected

## Out of scope here

Commercial packaging, pricing and licence text; pack-specific reports (RPT-16, Pack, not S5); the export implementation (RPT-23, PLT-31); in-product usage metering.

## Open questions

- For Scott: confirm the 50 000 row default and the wording "no export quota; one per-job row cap equal for all" as the meaning of "unlimited exports".
- Spec-accuracy note: the requirement says unlimited exports and the Run 5 rule says 50 000 rows per export; this entry resolves the conflict as above (grounding_B gap 7) and does not remove the cap.

## Test notes

structural: `NoTierGatingTests` with failing control; the `reporting.export` rule seed entry and its bounds. integration: AC1 to AC5, AC7, AC8 with volume fixtures built by script (not by UI). unit: cap check before first byte. docs: `docs/reporting` states the cap and the policy.
