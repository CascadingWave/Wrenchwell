---
id: FLT-47
title: "Qualification evidence retention"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R4"
status: Resolved
source: "F4 file row FLT-47 (F4-F); FG1; grounding G4 (FLT-47)"
tag: PARTIAL
decisions: ["FL6", "FL20", "FL26", "FL30"]
owner-overlap: "PLT-23 (retention), PLT-15 (deactivation), PEN-15/16 (floor, later_of anchors), PEN-29 (ended_on), FLT-21 (same anchored-retention machinery, R3), FLT-41 (state program: no evidence), FLT-44, FLT-45"
screens: ["Pending anchors (existing retention screen)", "Pack records (existing generic list and detail)"]
components: []
---

# FLT-47 - Qualification evidence retention

## Requirement

**Qualification evidence retention.** Evidence is kept while the person performs periodic inspections (or acts as brake inspector) and for 1 year after. The anchor is an "ended" date on the role (set by a permitted user when the person stops that duty, or when the person is deactivated, PLT-15). Evidence is not required for inspections done under a State periodic inspection program (FLT-41); the pack does not ask for it there. While the role has no ended date, nothing expires. Extension point: PLT-23, PLT-15. **CORE GAP FG1.**

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.19(b); 396.25(e); CORE PLT-23

Open question (F4 file): none

## Grounding

Tag: PARTIAL, leaning NET-NEW for the anchor. REUSE: `ended_on` and its end route, the retention policy shape with anchors, floor and acknowledgment (Run 9, PEN-15/16), the daily anchored pass for pack records, `retention/pending-anchors`. NET-NEW (additive): the `qualification.ended` anchor made available, deactivation ending the role, one inclusive meaning of "ended" in both code paths.

- `ended_on` is set by `POST /qualifications/{id}/end` (Api/Endpoints/PeopleAccessR4Endpoints.cs:25, Identity/QualificationsR4.cs:194, reason 3 to 1000, audit `identity.qualification.ended`), by an edit carrying `EndedOn` (Qualifications.cs:233), and on a role change (Qualifications.cs:258).
- Deactivation does not end roles: Identity/UserAndRoleServices.cs:198 `DeactivateAsync` has no reference to qualifications.
- Anchor source `qualification.ended` is registered but `Unavailable` (Retention/RetentionAnchors.cs:25, :33); `OwnAsync` (:70-95) has no case; a policy naming it is refused 422 `anchor_source_unavailable` (PackRecordContracts.cs:59).
- Retention policy shape (period_value, period_unit, anchor_kind, anchor_event, anchor_link_relation, floor_value, floor_unit): Data/Setup/SystemSeeder.Packs.cs:89-120. The daily anchored pass reads pack records with `ClosedAt != null` (Retention/RetentionService.cs:760); a record with no stamp is never purgeable (:28).
- "Ended" disagrees inside the repo: Identity/QualificationsR4.cs:173 (`ended < today` means ended, so current ON the ended date) against Assets/EquipmentR12.cs:290 (`EndedOn == null || EndedOn > today`, so NOT current on the ended date); Qualifications.cs:388 excludes status `ended`.

Findings:
- F4-FLT-47a: "or when the person is deactivated" has no behaviour in code; added here, person-only (FL6).
- F4-FLT-47b: the "ended" date semantics differ; FL6 rules inclusive: current on the ended date, and the two paths are aligned.
- F4-FLT-47c: F4 section 8 describes FG1 as unbuilt; Run 9 built later_of, linked anchors and the floor for pack records. The remaining gap is the qualification anchor (core records are FLT-21, R3).
- F4-FLT-47d: an outside inspector has no qualification row, so the ended date lives on the evidence record (a layout field set by addendum); the anchor resolver reads the linked qualification when a link exists and that field otherwise. This is one additive rule inside the one anchor; it is not a ruling, flagged for the orchestrator.

## Design

- Anchor made available (additive): `RetentionAnchors.QualificationEnded` leaves the `Unavailable` list; `OwnAsync` resolves it for a pack record in two steps: the linked `qualification` row (link kind added in the FLT-44 migration, relation `pack_record.qualification`) gives `ended_on`; with no link the record's effective `ended_on` layout field (record plus addenda) is used. No ended date resolves to "unresolved": no stamp, listed by `GET /records/retention/pending-anchors` (`records.view`) as "waiting for the ended date".
- Policy (pack data, record types `periodic_inspector_evidence` and `brake_inspector_evidence`): `period_value 12`, `period_unit month`, `anchor_kind event`, `anchor_event qualification.ended`, `floor_value 12`, `floor_unit month`, `purge false`. The floor can only be lowered with the Run 12 acknowledgment (`retention.acknowledge_floor`, RS retention). Counting: the ended date is day zero; the review date is the same calendar day 12 months later.
- Inclusive "ended" (FL6): `EquipmentR12` current test becomes `EndedOn == null || EndedOn >= today`, matching `QualificationsR4` (`ended < today` means ended). A structural test pins both paths to one shared helper, so they cannot diverge again.
- Deactivation ends roles (additive, person-only): `DeactivateAsync` sets `ended_on` to the deactivation date in the user's home site time zone for every active qualification whose type has `ends_on_deactivation` (pack data, true for both inspector types), in the same transaction, with `identity.qualification.ended_by_deactivation` per row. The route is the existing user deactivate route (`users.administer`); it is a person action, so AI, rule, import and sync actors are refused as for any user change. Reactivating the user does not clear `ended_on`; a new qualification is recorded. RS: roles, audit, retention.
- Correcting an ended date after the stamp: only through `POST /qualifications/{id}/end` data or an addendum with a reason; a correction that would shorten the retention period is refused 409 `retention_period_shortened`; one that lengthens it moves the stamp and audits (build confirms the as-built restamp behaviour and keeps this refusal).
- State program: requirement rows get an additive optional `skip_when` (record field, value) so the signing check of FLT-46 does not fire when the R3 report layout field `inspection_program` is `state`; the pack never asks for inspector evidence there. Nothing else changes for state-program reports.
- Audit: `records.retentionstamp.anchored` (existing; payload anchor source, ended date, review date), `identity.qualification.ended` (existing), new `identity.qualification.ended_by_deactivation`. Retention record types: the two evidence types above (`purge:false`).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: evidence for an inspector who is still working must never be purgeable; "no ended date, no stamp" is the right failure mode.
- Priya Nair [SME]: deactivating a user is an admin action people do in bulk on a Friday; the roles ending must be listed in the confirmation, not a surprise.

## Acceptance

### FLT-47-AC1: evidence is kept until 1 year after the ended date (source acceptance)
- **Given** the signed `periodic_inspector_evidence` record for employee Luis Ortega at Depot North, his qualification linked to it, and no ended date
- **When** the daily anchored pass runs on 2027-06-30, and later an authorized user ends the qualification on 2027-06-30 with reason "Moved to dispatch" and the pass runs on 2027-07-01
- **Then** on the first run no stamp exists and the record is listed as "waiting for the ended date"; on the second a stamp with review date 2028-06-30 is written (`records.retentionstamp.anchored`), and the record is not purgeable before that date or under a legal hold

### FLT-47-AC2: deactivation ends the inspector roles
- **Given** employee Marcel Landry with active `periodic_vehicle_inspector` and `brake_inspector` qualifications, and administrator Dana Whitfield with `users.administer`
- **When** Dana deactivates Marcel on 2027-09-15 (America/Chicago)
- **Then** both qualifications get `ended_on` 2027-09-15 in the same transaction with two `identity.qualification.ended_by_deactivation` rows; Dana's confirmation lists the two roles; a deactivation by an AI actor or an import is refused as for any user change and ends nothing

### FLT-47-AC3: "ended" is inclusive in both code paths (alignment)
- **Given** a qualification with `ended_on` 2027-09-15
- **When** the assignment check runs on 2027-09-15 and on 2027-09-16, through `QualificationsR4` and through the equipment operator check (`EquipmentR12`)
- **Then** on 2027-09-15 both report the qualification current, on 2027-09-16 both report it ended; a structural test fails if the two paths use different comparisons

### FLT-47-AC4: no ended date means nothing expires (negative)
- **Given** an evidence record of an inspector still working, retention period 12 months, and an administrator trying to lower the floor
- **When** the administrator sets the period to 6 months without the acknowledgment, and a purge job runs on 2030-01-01
- **Then** the save answers 422 `retention_period_below_floor`, nothing is stamped or purged, and the record is listed as waiting; with the acknowledgment (`retention.acknowledge_floor`, reason recorded) the lower period applies only from the approval date

### FLT-47-AC5: state-program inspections do not ask for evidence
- **Given** the R3 periodic report PIR-0011 with `inspection_program` `state` signed by Paul Arceneaux, who has no inspector qualification
- **When** Paul signs on 2027-03-14
- **Then** no qualification warning is returned and no notice is sent; the same signer on an own-shop report PIR-0012 gets 409 `qualification_warning`

### FLT-47-AC6: isolation and audit
- **Given** Alpha's stamped evidence record, an administrator of Bravo, and an Alpha user at Depot South only
- **When** each calls `GET /records/retention/pending-anchors?recordId={id}` and `GET /pack-records/{id}/retention`
- **Then** both get 404 with the unknown-record body; negative control NC1 (Alpha's Depot North user reads the stamp, 200) and NC2 (Alpha's user adds an addendum, 200); the stamp write produced one `records.retentionstamp.anchored` row in the same transaction

## Deferred

None. Whether a 1-year-after reading holds for inspectors of an outside garage is the counsel question (FL30).
