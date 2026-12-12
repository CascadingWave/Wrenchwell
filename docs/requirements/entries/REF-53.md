---
id: REF-53
title: "Retrofit or retirement plan signed by an authorized official, with completion clock"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R5"
status: Resolved
source: "F5 file row REF-53 (S84 84.106(h), (l)(8); S82 82.157(h), (l)(6); SME:CL, WF); grounding G4 (REF-53)"
tag: PARTIAL
decisions: ["RR12", "RR13", "RR17", "RR20", "RR11", "RR29", "RR4"]
owner-overlap: "REF-45 repair outcome (R4, failed outcome reminder), REF-57 authorized official (same round), REF-34 mothball pause (R3), REF-35 versions (R3), REF-56 data package, REF-70 AI limits (R7), REF-65 addenda only (R6)"
screens: ["Plans (refrigerant/plans)", "Plan detail with 'who may sign' panel", "Plan trigger entry on the exceedance"]
components: ["retrofit_retirement_plan record type", "plan_trigger entry kind on the exceedance layout", "clock templates ref84.plan, ref84.plan_completion (R3), ref82.plan_completion (R5, capped)", "PackRecordEffects satisfy_clock and start_clock", "R4 IPackEntryHook handler for plan_trigger", "restrict_signing_to_templates"]
---

# REF-53 - Retrofit or retirement plan signed by an authorized official, with completion clock

## Requirement

**Retrofit or retirement plan.** The plan clock (30 days) starts on any of three triggers: the owner chooses to retrofit or retire rather than repair; the owner fails to act on an exceeding appliance; the appliance keeps leaking above its rate after the required repairs and tests. The plan record holds the fields of the source, items (i) to (vii): identification and location; type and full charge of the present refrigerant; type and full charge of the new refrigerant if retrofitted; itemized conversion procedure; plan for recovered refrigerant; plan for the appliance if retired; and a completion schedule that does not exceed one year. The plan is signed by an authorized company official, dated, and available at the site in electronic form. A completion clock runs from the plan date; the maximum (12 or 13 months) is rule-set content. A retrofit also carries the rule that all identified leaks are repaired. Mothball pauses these clocks (REF-34).

Priority (F5 file): Must (Pack-1)

Source (F5 file): S84 84.106(h), (l)(8); S82 82.157(h), (l)(6) [V]; SME:CL, WF

Open question (F5 file): AI may not draft the plan (REF-70); the 12 versus 13 months difference (Q16)

## Grounding

Tag: PARTIAL. Plan as a regulated pack record with slots, lock on signing and addenda only is built (Run 12); required items, entries and a document reference exist; the clock keys and the official check are additive.

- Lock and addenda: `lock_on_signing`, `PackRecordService.AddAddendumAsync` (`PackRecordService.cs:908-1000`), slot rules (`M095:119`).
- Required items: `required_at certify`, `entry_kinds` (`PackRecordR12Support.cs:79-83`); document reference field and register (M099).
- Person-only gate with the refusal event `records.regulatedaction.refused`; AI drafting limits are REF-70.
- Mothballed is a built asset status (`AssetContracts.cs:9`); the clock pause is PEN-04 (`DeadlineClocksRun9.cs:181`) with the R3 filter (RR12).
- Run 14: RR12 (the pack clock handler provisions capped and fixed-date clocks; the second date of a cap lives on the clock), RR17 (a failed repair outcome starts the plan clock; 12 calendar months from content), RR20 (official enforced on the signing path).

F5- findings (G4):
- F5-REF-53-1: CG11 is STALE: `record_types[].regulated` plus layouts is the registration.
- F5-REF-53-2: a signed copy attached by a person is not a signature; the plan locks only by the official's signature slot; an attached copy is a `document_ref` on the same record (REF-57).
- F5-REF-53-3: mothballed is a status (CG13 stale for the status); the plan clocks pause, the regulated inspection PM does not (RR18).
- F5-REF-53-4: 12 versus 13 months is two clock templates selected by rule set; for the 82.157 set the limit is "within one year of the plan date, not to exceed 13 months from when the plan was required", which is a capped clock (12 months from the plan date, cap 13 months from the required date, lesser wins).
- Added by this spec: entries are human-only, so the three triggers are recorded by a person as an entry `plan_trigger` on the R4 exceedance record (the failed outcome and the overdue repair clock of R4 only remind); the plan completion clock starts from the DB-clock signing date, not from a typed date.

## Design

- Content: record type `retrofit_retirement_plan` (regulated, lock on signing, one slot `official`); layout of spec 2.4 with the source items as data labels, `option`, `required_date`, `plan_date` (system), `completion_target_date` (warning if later than the content maximum, never clamped), `leaks_repaired_commitment`, `site_copy` document, `authorized_official`, `signature_mode`, `signed_copy`, `slot_signers {official authorized_official}`, `restrict_signing_to_templates [authorized_company_official]` (REF-57), `event_payload_fields [rule_set, option]`; entry kinds `procedure_step`, `completion` (post_lock); list `ref_plan_trigger_kinds`.
- Triggers: a person with `refrigerant.approve` adds entry `plan_trigger` (kind from the list, date not future) to the exceedance record; a handler on R4's `IPackEntryHook` calls R3's `IReviewClockStarter.StartAsync(ref84.plan, ...)` with start date = the entry date and start key `plan:<exceedance id>`, the same key R4 uses when a repair outcome turns failed, so the clock starts once whichever comes first and a second trigger never restarts it. The template `ref84.plan` (30 days) is shipped by R3 (marked hook R5); there is no `ref82.plan` (the F5 file gives the 30 days only for 84.106; Q-R5-6).
- Signing: the official holds `authorized_company_official` by assignment at the record's site (RR20, REF-57); required items per option must be present (422 listing every missing field); retrofit needs the new refrigerant, the procedure entries and `leaks_repaired_commitment` true; retire needs the plan for the appliance; the exceedance's leak list is shown read-only with each leak's status and a warning (never a block) for any leak still "identified". At signing: plan date = site-local date of the signature (DB clock), the effect `satisfy_clock` closes the plan clock with reason `plan_signed`, and the completion clock starts.
- Completion clocks: `ref84.plan_completion` (12 months, shipped by R3, started by the `on_lock` effect through the port with start date = plan date, start key `plan_completion:<plan record id>`); `ref82.plan_completion` (shipped by R5: kind capped, length 12 months from the plan date, cap 13 months from `required_date` passed as the second input; lesser wins; the month cap is an additive R3 item); chosen by the plan's rule set in the effect data; pause and resume on the mothball filter (R3); the due date is shown with content version, citation and "unverified".
- Completion: a person adds post_lock entry `completion` (date, retrofit done or appliance retired, note); effect `on_entry_added satisfy_clock` closes the completion clock with reason `plan_completed`. The plan never auto-closes or moves a date.
- AI and rules: structural tests prove no AI draft button, no AI or rule actor can create, edit or sign a plan (RR29); a rule may notify the coordinator.
- Data package: REF-56 lists the plan fields; the plan is never filed by the product.
- Audit: existing `records.packrecord.*`, `records.packentry.added`, `records.packsignature.signed`, `records.signature.refused`, clock events; new `records.packeffect.applied`. Permissions: `refrigerant.create` for triggers and drafts; signing by the official only.
- Retention: R6 defaults. Migrations: none.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: plans are written by the refrigerant coordinator and signed by someone in the front office who has never seen the unit; the screen must show the leaks and the conversion steps next to the signature line [INF].
- Walter Fontaine [SME]: the plan date is the signing date the system recorded, not a date someone typed; the 12 or 13 months run from there under the rule set the customer chose [INF, U].
- Priya Nair [SME]: nothing AI-generated in the plan text; the structural test is the proof, not a policy page [INF].

## Acceptance

### REF-53-AC1: a recorded trigger starts the plan clock once
- **Given** Alpha, exceedance record EX-2027-007 on RC-204 (84.106 set) and Marcus Bell with `refrigerant.approve`
- **When** Marcus adds an entry `plan_trigger` kind "owner chose to retrofit or retire" dated 2027-05-03, then a second entry kind "continued to leak after repairs" dated 2027-05-20, and the starter job runs twice
- **Then** exactly one review task and one clock `ref84.plan` exist (start key `plan:<EX-2027-007>`, also when R4's failed-outcome start fires later), due 2027-06-02 (start day 0, last day inclusive), the second entry does not restart it, and a trigger dated in the future is 422

### REF-53-AC2: cannot be final without the official's signature (source acceptance)
- **Given** a complete retrofit plan draft linked to EX-2027-007, Dev Patel (planner with `pack_records.sign`, no official template) and Rita Vasquez holding `authorized_company_official` at Cold Store 2
- **When** Dev signs the official slot, then Rita signs on 2027-05-20
- **Then** Dev gets 403 `template_required` with one `records.signature.refused` row; Rita's signature locks the plan with plan date 2027-05-20, the clock `ref84.plan` closes with reason `plan_signed`, and `ref84.plan_completion` starts due 2028-05-20 showing "12 months", the citation and "unverified"

### REF-53-AC3: 82.157 set, lesser of the two limits
- **Given** an appliance on the 82.157 set, `required_date` 2027-05-03, and a plan signed on 2027-05-20, and a second case signed on 2027-07-15
- **When** the capped clock `ref82.plan_completion` starts
- **Then** the first is due 2028-05-20 (12 months from the plan date, before the 13-month cap 2028-06-03), the second is due 2028-06-03 (the cap wins over 2028-07-15), and both lines are shown on the clock

### REF-53-AC4: missing items are listed together
- **Given** a retrofit draft without the new refrigerant, without procedure steps, without the plan for recovered refrigerant and with `leaks_repaired_commitment` unticked
- **When** the official signs
- **Then** 422 lists every missing field and `must_be_true`, nothing is locked and no clock changes; a retire plan without "plan for the appliance if retired" is 422 likewise

### REF-53-AC5: mothball pauses the completion clock
- **Given** the completion clock due 2028-05-20 and RC-204 mothballed on 2027-06-01 (status change with the mothball filter) and returned on 2027-09-01
- **When** the status changes occur, and separately an unrelated status change (in service to standby) occurs
- **Then** the clock pauses on 2027-06-01 and resumes on 2027-09-01 with the due date recomputed as R3 defines (resume date as day 0 plus the days left; the vector is pinned from R3's pause tests, not re-derived here), the unrelated change pauses nothing, and the inspection PM of REF-48 is untouched

### REF-53-AC6: AI and rules cannot draft or act (negative)
- **Given** an AI session, a rule action and an import batch
- **When** each tries to create, edit, sign or add a `completion` entry to a plan, and the plan form is opened
- **Then** each is 403 `regulated_action_person_only` with `records.regulatedaction.refused`, the form has no draft-with-AI button (structural test), and a rule that only notifies the coordinator of an open trigger is allowed

### REF-53-AC7: signed copy path, completion and addenda
- **Given** a plan with `signature_mode attached_copy` and no document, and an official without an account whose sign-only account is scoped to this record type and slot
- **When** Rita signs without the document, then with the document; later a person adds a `completion` entry on 2028-03-01, and another person corrects `completion_target_date` by addendum with a reason
- **Then** the first is 422 `required_field` (`signed_copy`); the second locks with the packet line "uploaded copy"; the completion entry closes the completion clock with reason `plan_completed`; the addendum is dated, the original text stays visible, and a reopen is 409 `record_locked`

### REF-53-AC8: replay, concurrency and isolation
- **Given** a plan ready to sign and two officials at the same site
- **When** the sign request is sent five times and, in a second case, both officials sign at once; and Bravo's administrator reads the plan
- **Then** one lock, one `plan_signed` closure and one completion clock result (replays 409 `record_locked`); in the race one signature wins and the other is 409; Bravo gets 404 with the same body as a missing id; NC1 (Rita reads, 200), NC2 (Rita signs a valid draft, 200)

## Deferred

Moving the plan completion due date after a recorded schedule extension (Q-R5-7, REF-54); the automatic derivation of the three triggers (R4 reminders only; a person records the trigger); 82.157 extensions that depend on sections not read (Q16).
