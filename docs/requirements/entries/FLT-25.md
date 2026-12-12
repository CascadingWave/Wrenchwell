---
id: FLT-25
title: "No-defect check as a per-site setting, one screen, one confirm"
module: "Pack B Fleet (FLT)"
priority: Should
phase: run13
slice: "F4"
round: "R2"
status: Resolved
source: "F4 file row FLT-25 (F4-D); grounding G2 (FLT-25); section 6 disagreement 1"
tag: PARTIAL
decisions: ["FLD2", "Addendum FL3", "Addendum FL10", "Addendum FL23", "PD17"]
owner-overlap: "FLT-23, FLT-30 (refuse on a held vehicle), FLT-56 (protected attributes, R1 and R5), PMS-23, PLT-36, PLT-37 (rules data)"
screens: ["Fleet settings (new thin admin screen, per site)"]
components: []
---

# FLT-25 - No-defect check as a per-site setting

## Requirement

**No-defect report policy.** The source does not require a report when no defect is found or reported. A pack setting (per organization or site) chooses whether drivers also record a "no defects found" check: on or off. When on, it is **one quick screen, one confirm, stamped with the signed-in driver and time, and no work order** (PD17). The setting and its reason are logged. Extension point: PMS-23, PLT-36.

Priority (F4 file): Should (Pack-1)

Source (F4 file): REG [V] 396.11(a)(2)(i) last sentence; CORE PMS-23, PD17; SME:TB, RT

Open question (F4 file): Default on or off? Terrence: on (proof the check happened). Rosalie: off unless the customer insists. Orchestrator to rule (FLD2)

## Grounding

Tag: PARTIAL. REUSE: the one-screen, stamped, no-work-order pattern (PD17), the draft and second-approver pattern for configuration data, the audited change log. NET-NEW: a per-site, reasoned, approved pack setting, and the setting-driven behaviour of the Fleet type rules.

- PD17 as built: pre-use stamps user and time and creates a work order only on a defect (`InspectionService.cs:738-835`; pass instance `PreuseInstanceAsync` `:850-860`).
- Settings as data today are organization-wide: rule sets take `OrgId`, not a site (`RulesService.cs:79-82`); a draft carries a citation, not a reason (`RulesService.cs:68,74,94`); two-person approval `IApprovalPolicy.EnsureSeparateApprover` (`RulesService.cs:97-117`, CO-R7-3 pattern).
- Per-site switch with reason exists only for the pack itself (`app.pack_switch`, M006:34; `change_reason`, M006:42).
- Retention of changes: config change log (`ConfigChangeLog.cs:120-125`).

Findings:
- F4-FLT-25-a: "per organization or site": rule sets are organization-wide (`RulesService.cs:79-82`); a per-site value needs its own site-keyed store.
- F4-FLT-25-b: "the setting and its reason are logged": rule drafts carry a citation, not a reason (`RulesService.cs:94`); the reason is net-new.
- F4-FLT-25-c: "Extension point PLT-36": no PLT-36 entry was found in this range; the code home is PLT-37 rule data (`system-seed.json` `rule_sets`). This entry does not use a rule set.

## Design

- New table `app.pack_site_setting` (new migration, number assigned at build; additive): `id` (UUIDv7), `org_id`, `site_id` null (null is the organization value), `pack_code`, `setting_key`, `value` jsonb, `reason` text not null (3 to 500 characters), `effective_from` date, `status` (`draft`, `approved`, `superseded`, `withdrawn`), `drafted_by`, `drafted_at`, `approved_by`, `approved_at`, `supersedes_id` null, `row_version`; composite PK (org_id, id), FORCE RLS `ww_tenant_isolation`, no DELETE grant, `tg_bump_row_version`, `tg_reject_delete`, `tg_immutable_keys`, a freeze trigger on non-draft rows, an index per FK; one row in `SchemaCatalogExtras`, an isolation class with `NC1_`/`NC2_` methods. Other Fleet settings of this round use the same table (see the shared list in the functional spec); R1 or R5 (FLT-56) must reuse it, not fork it.
- Resolution: the site row in force wins, then the organization row, then the pack default declared in the manifest key `pack_settings` (item: key, type, default, protected true). Default for `fleet.dvir.no_defect_check` is `true` (FLD2, accepted).
- Approval path (FL3, RS roles, audit): `PUT /fleet/settings/{key}` drafts (value, site, reason, effective_from not in the past); `POST /fleet/settings/{id}/approve` needs a different administrator (`IApprovalPolicy.EnsureSeparateApprover`, fixed separation, as CO-R7-3); `POST /fleet/settings/{id}/withdraw`. Both need `configuration.edit` at the site (all sites for the organization row). The change takes effect from `effective_from` after approval. Person-only: an actor of kind AI, rule or import is refused 403 `person_only` (Run 12 S27 guard); CSV import, bulk edit and rules cannot write this table (structural test over writers).
- Behaviour: with the setting on, `POST /fleet/dvir` with `check_kind = no_defect` (no defect, no `other` text) is accepted as one confirm (signed with the simple signature: confirm on a personal device, own PIN on a shared device), no work order, no hold. With it off, a no-defect post is refused 409 `fleet_dvir_no_defect_check_off`, and the start screen offers only "Report a defect". A held vehicle refuses a no-defect post whatever the setting (FLT-30).
- Audit (same transaction): `config.packsetting.drafted`, `config.packsetting.approved`, `config.packsetting.rejected` (value old and new, site, reason, actor kind and source). Retention: kept with the audit trail; the row is immutable once approved. Thin admin screen `/fleet/settings`: list per site, drafts with approve and withdraw.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: with the check on, an auditor sees proof that the check happened on the days nothing was wrong [INF].
- Rosalie Thibodeaux [SME]: every extra confirm is a reason to skip the app, so the screen is one confirm and nothing else; the default is the Orchestrator's call, already ruled ON (FLD2) [INF].

## Acceptance

### FLT-25-AC1: setting on gives one confirm, no work order (source acceptance)
- **Given** `fleet.dvir.no_defect_check` effective true at Depot North, tractor T-114 with no hold, driver Jamal Reyes
- **When** on 2027-03-09 at 17:42 America/Chicago Jamal posts `POST /fleet/dvir` with `check_kind = no_defect` and his confirm
- **Then** the report is signed and stamped with Jamal and the server time, no work order and no hold are created, no `defect` entry exists, and `fleet.dvir.reported` is audited with check_kind no_defect

### FLT-25-AC2: setting off refuses a no-defect post (negative)
- **Given** an approved Depot North value false effective 2027-03-15
- **When** on 2027-03-16 Jamal posts a no-defect report for T-114
- **Then** the answer is 409 `fleet_dvir_no_defect_check_off`, nothing is written, and a post with one defect is still accepted

### FLT-25-AC3: change needs a reason and a second administrator
- **Given** administrator Harriet Boyd and a second administrator Colin Pratt of the same organization
- **When** Harriet drafts false for Depot North with reason "Drivers report only defects; customer decision 2027-03-10" and tries to approve it herself, then Colin approves
- **Then** Harriet's approval is refused 403 (separate approver), Colin's succeeds, the old value is superseded, until `effective_from` the old value applies, and `config.packsetting.drafted` and `config.packsetting.approved` hold the reason, site and both actors

### FLT-25-AC4: person-only and import cannot change it
- **Given** an AI actor, a rule action and a CSV import row naming `fleet.dvir.no_defect_check`
- **When** each tries to draft or approve the value
- **Then** each is refused (403 `person_only` or import row rejected "protected attribute") and no `pack_site_setting` row is written; the attempt is audited with actor kind and source

### FLT-25-AC5: site scope and isolation with negative control
- **Given** organization value true, Depot South value false, Alpha's drivers at both depots, and administrator Colin Pratt of organization Bravo
- **When** a Depot South driver posts a no-defect report, and Bravo's administrator calls `GET /fleet/settings` and drafts a value for Alpha's Depot North
- **Then** the Depot South post is refused 409 `fleet_dvir_no_defect_check_off`, Bravo's list shows only Bravo rows and the draft answers 404 with the unknown-site body; negative control NC1 (Alpha administrator lists, sees own rows) and NC2 (Alpha administrator drafts, 200)

### FLT-25-AC6: concurrent approvals
- **Given** one draft awaiting approval
- **When** two other administrators approve it at the same moment
- **Then** exactly one approval wins, the other gets 409 `setting_not_draft`, and one `config.packsetting.approved` row exists
