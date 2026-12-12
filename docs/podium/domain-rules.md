# Wrenchwell - Domain Rules (`[DOMAIN_RULES]`)
**Version:** v1 | **Date:** 2026-10-30 | **Author:** Orchestrator (Claude-assisted, Podium 2 onboarding)
**Status:** Active. Read by Developer and Compliance/Security Engineer at Session Startup step 9, before Gate 3. Source of the standing rulings: `Products/Wrenchwell.json` (`domain_rulings`) and the decision register (`Business_Requirements/cmms-decision-register.md`). **Approved register decisions are binding; "working default" items are not yet ruled.** If this file and the register disagree, surface it to the Orchestrator; do not pick.

> The requirements were drafted by an AI SME panel only. No human practitioner has reviewed them (P11); human review happens after there is a demo. Personas are lenses, not experts. No agent or persona gives legal, regulatory or compliance sign-off; risks are flagged for counsel and qualified advisors.

## Standing rulings

1. **A closed work order is locked.** Corrections are dated addenda with a reason (WOM-30).
2. **Users and assets are deactivated or retired, never deleted** (PLT-15, AST-16).
3. **No user delete action on a record inside its retention period.** The default after expiry is keep (D10, WOM-49).
   Hard-delete exception (the one named exception that CLAUDE.md refers to): `app.saml_assertion_seen` (M027, C-01) is a technical replay table with no personal data, no audit meaning and no retention class; the Worker deletes its rows after `expires_at` (SamlReplayPurgeJobs, R2-40). No other table may be hard-deleted, except the configuration and scratch rows named next.
   Named configuration and scratch deletes (Run 7 fix round 3, FR-R7-3; Scott approved naming them here; they hold no record of a retention class): the `app.idempotency_key` row of a failed write (`ClientOperations`), the role rows of an asset edit restriction replaced on save (`Restrictions`), the field links of an asset class replaced on save (`AssetClassService`), the allowed-parent rows of a location type replaced on save (`LocationTypeService`), the weekly pattern rows the site calendar replaces on save (`SiteCalendarService`), and the derived closure tables (`app.location_closure`, `app.asset_closure`) rebuilt on a move; every such change is audited on its owner, except the idempotency row of a write that never happened (nothing to audit). Beyond these, rows leave only through the retention purge engine (`RetentionService`: after expiry, an approved purge and no legal hold), and the stored bytes (not the row, not its audit) of an expired queued report export are removed by the content sweep (FR-R7-1).
   Join rows without their own retention record type (REL-R7-3, docs/audit/table-registration.md; never purged on their own, kept with their parent and audited): `app.work_order_approval`, `app.work_order_assignment`, `app.team_member`, `app.team_role_assignment`, `app.delegation`, `app.invitation`, `app.notification`, `platform.organization`.
4. **A legally required permit is a hard stop with no override.** An internal permit warns and requires a reason (D4a).
5. **Safety steps and permits may block the start of work, never the closing of finished work** (D4).
6. **Return to service after an out-of-service event needs a recorded sign-off.** Safety-critical assets need a different qualified person to sign (D2, D2a; WOM-47).
7. **Regulatory numbers, intervals, retention periods and templates are data,** with version, source citation and effective dates, not code (PLT-37). Where data cannot express a rule, a **named code extension point** carries it (panel review R-14).
8. **Calculations and arithmetic are deterministic code, never a model:** leak rates, due dates, deadline clocks, KPIs (DI4, working default).
9. **English only, USD only; WCAG conformance N/A** (P3). Baseline usability still applies.
10. **CascadingWave owns the product and all its materials** (P10).
11. **The audit service is append-only,** and the application's database role cannot change it (PLT-22). Provenance fields are reserved for AI (AIF-04).
12. **A PM with a legal maximum interval cannot drift past it.** A deadline clock starts from its event, supports extension and escalates (PMS-21).
13. **AI is shipped after the core (P6),** every AI feature sits behind a tenant switch that is off, and AI output never reaches a regulated record without a person.
14. **No human SME or customer conversations until a demo exists** (P11). The Orchestrator is the only decider; AI personas recommend.
15. **Name and domain:** trademark and domain clearance for "Wrenchwell" is open (F5), a release blocker, not a build blocker.

## Overlap owners (panel review section 3 applies, DR4)
One owner per overlapping concept: notifications PLT-27; CSV import PLT-31; retention PLT-23; audit PLT-22; roles PLT-16; qualifications PLT-18; meters PMS-20; bill of materials INV-06; inspection tracker PMS-22 with WOM-50 as its record; data quality RPT-18; signatures WOM-51; out of service WOM-47; documents AST-19.

## Offline clauses
Items PLN-07, AST-19, AST-24, INV-04, INV-08 and WOM-23 have offline clauses delivered in 1b; their online behavior is in 1a (DR1).

## Domain amplification criteria (`[DOMAIN_AMPLIFICATION_CRITERIA]`)
A finding is worse than ordinary software here when it: lets one org see or change another org's data; lets a regulated record (inspection record, permit, certification, signature, audit trail, retention) be altered, back-dated, deleted or left unsigned; weakens a legal hard stop (permit, maximum inspection interval, deadline clock); computes a compliance figure or KPI differently from the definition displayed; or lets AI output reach a regulated record without a person. These are Tier 1 candidates. The Orchestrator, not the audit agent, assigns the tier at Gate 4. Everything else is Tier 2: tracked, never silently dropped.

## Open items that do not block build
Trademark and domain check (F5); GitHub invitation and two-factor authentication for Eli (F6); store seller identity and distribution model (DE8b, DE8c, before the first store submission); unread regulation sections and the 49 CFR 396.3 amendment of 2026-07-21 (F8, before packs); AI decisions DI1 to DI6 (working defaults); human SME and customer conversations (P11); industry packs and their SMEs (after Phase 1a starts).

---
*Wrenchwell_domain-rules v1 - created at Podium 2 onboarding (2026-10-30). Staged for `docs/podium/domain-rules.md`.*
