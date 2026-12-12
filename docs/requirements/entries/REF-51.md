---
id: REF-51
title: "Inspection relief for ALD-covered parts, validated at signing"
module: "Pack C Refrigerant (REF)"
priority: Should
phase: run14
slice: "F5"
round: "R5"
status: Resolved
source: "F5 file row REF-51 (S84 84.106(g)(4); S84 84.108(d)); grounding G4 (REF-51)"
tag: PARTIAL
decisions: ["RR19", "RF10", "RR13", "RR4"]
owner-overlap: "REF-49 (the inspection record holds the category), REF-50 (ALD, audit and calibration PMs, coupling), REF-48 (the appliance schedule keeps running), PMS-14 (regulated PMs are not suspended)"
screens: ["Leak inspection form (part category 'covered by ALD')", "ALD detail (status text)"]
components: ["sign_preconditions kind entry_requires_current", "ruleSet refrigerant.rule.84_106.ald relief_requires", "AssetCouplingService.UnitsOnAsync", "IOverdueRegulatedReader.ForAssetAsync"]
---

# REF-51 - Inspection relief for ALD-covered parts, validated at signing

## Requirement

**Inspection relief for ALD-covered parts.** Leak inspections for the covered portion pause only while the ALD's audit and calibration are both current. The rest of the appliance stays on its inspection schedule. A lapse restores the schedule at once with a due date. The source wording differs ("or" in one paragraph, "and" in another); the pack uses the stricter reading and flags the wording.

Priority (F5 file): Should (Pack-1)

Source (F5 file): S84 84.106(g)(4); S84 84.108(d) [V]

Open question (F5 file): "audited or calibrated" versus "audited and calibrated" (Q9)

## Grounding

Tag: PARTIAL (modelled in the inspection record; NET-NEW only if a whole-appliance pause were wanted). RR19: relief is a "covered by ALD" part category validated at signing, not a per-portion PM pause.

- A regulated PM instance cannot be auto-suspended (PMS-14, `PmGenerator.cs:196`); a manual suspend of a regulated PM needs a proposal (`PmScheduleService.cs:143-148`); the only condition seam is `IPmConditionTrigger` (`PmR4Contracts.cs:57-63`), which decides when a PM generates, not a pause.
- Currency is readable: the ALD's PM instances (`PmInstance.EffectiveDueLocalDate`, `PmShared.cs:117-122`) and `IOverdueRegulatedReader.ForAssetAsync`.
- Parts not inspected categories already live on the inspection record (REF-49).

F5- findings (G4):
- F5-REF-51-1: the F5 text assumes a per-portion schedule; the schedule is per appliance (REF-48), and only the record can say which parts were not inspected. Resolution: the category "not inspected: covered by ALD" is accepted at the final signature only when an ALD is coupled to the appliance on the inspection date and the content `relief_requires` PM definitions of that ALD are both current (not past `HardMaxDueLocalDate`). A lapse becomes "category refused, inspection due as usual" with the reason text from data. No PM pause.
- F5-REF-51-2: the wording conflict is RF10: both-current is data (`relief_requires [audit, calibration]`), flagged in the notice, Q9 recorded.
- Risk (RS): if counsel requires a whole-appliance pause, a PM suspend reason `ald_relief` on a regulated PM without a proposal would be needed; recorded as a ruling for Owner.

## Design

- One generic layout precondition kind `entry_requires_current` in `sign_preconditions`: for entries of kind `part_not_inspected` whose category is `covered_by_ald` it requires (a) a coupling of kind "ALD covers appliance" active on the inspection date (`AssetCouplingService.UnitsOnAsync`), (b) the entry's `ald_asset` is one of the coupled units, (c) each PM definition code in `relief_requires` (content, default both audit and calibration) has an instance on that ALD that is not past its hard-maximum due date on the inspection date, read as of that date from the PM history (the audit record's performed date, not today).
- Refusals: 422 `ald_not_current` with the ALD tag, the lapsed definition and the due date in the body, 422 `ald_not_linked_on_date`; audited `records.signature.refused`. The technician then lists the part as inspected or chooses another category, and the appliance's own inspection is due as usual.
- Screens: the category shows the ALD status text ("audit current, calibration overdue since ..."); the appliance panel never shows a paused schedule.
- Audit: reuse `records.signature.refused`, `records.packsignature.signed` (payload lists the ALD and the currency read). No new event.
- Permissions: as REF-49 (`refrigerant.create`); reading currency needs no extra verb.
- Retention: R6 defaults; the currency evidence is inside the signed payload.
- Migrations: none.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: the tech sees "covered by ALD" and clicks it because the sensors are on; the product must check that the sensors were actually audited and calibrated that year, or the record says something false [INF].
- Walter Fontaine [SME]: a record signed with relief that was not current is the worst finding an inspector can make; refuse at signing, keep the reason [INF].
- Priya Nair [SME]: read the currency as of the inspection date from history, so a late-entered inspection is judged on the day it was done [INF].

## Acceptance

### REF-51-AC1: both current, relief accepted
- **Given** Alpha, appliance RC-204 coupled to ALD-7 from 2026-05-01, audit signed 2027-02-01, calibration signed 2027-02-10, and a draft inspection dated 2027-03-04 with part "evaporator section" category "covered by ALD" naming ALD-7
- **When** Tanya signs
- **Then** the signature succeeds, the signed payload lists ALD-7 with both currency dates, and the appliance's own inspection schedule is unchanged

### REF-51-AC2: calibration lapsed, relief refused and the schedule returns (source acceptance)
- **Given** ALD-7 with the last calibration 2026-02-09 (hard max passed on 2027-02-09), audit current, and the same draft dated 2027-03-04
- **When** Tanya signs
- **Then** 422 `ald_not_current` names "calibration overdue since 2027-02-09", the record stays draft, one `records.signature.refused` row is written; after Tanya re-lists the part as "otherwise inaccessible" or as inspected, the signature succeeds and the appliance's due date moves as for any inspection

### REF-51-AC3: audit lapsed, calibration current (the stricter reading)
- **Given** ALD-7 with calibration current and the last audit 2026-02-01
- **When** Tanya signs an inspection dated 2027-03-04 with the "covered by ALD" part
- **Then** 422 `ald_not_current` names the audit; the response is the same with the content `relief_requires` as shipped, and with a later content version setting `["audit"]` the same draft is accepted while earlier signed records keep the version they were signed under

### REF-51-AC4: judged on the inspection date, not today
- **Given** the lapsed calibration of AC2 renewed by a record with `performed_on` 2027-03-10, and a late-entered inspection dated 2027-03-04 signed on 2027-03-12
- **When** Tanya signs
- **Then** the relief is still refused (calibration was overdue on 2027-03-04); an inspection dated 2027-03-11 signed the same day is accepted

### REF-51-AC5: coupling must cover the date and the appliance
- **Given** the coupling of ALD-7 to RC-204 ended on 2027-02-28 and ALD-9 coupled to another appliance
- **When** Tanya signs an inspection of RC-204 dated 2027-03-04 listing ALD-7, and another listing ALD-9
- **Then** the first is 422 `ald_not_linked_on_date`, the second is 422 `ald_not_linked_on_date` (not a coupled unit of RC-204); an ALD of organization Bravo is 404

### REF-51-AC6: replay, concurrency and isolation
- **Given** a valid draft with relief and a concurrent recorded lapse
- **When** the sign request is sent five times, and in a second case a calibration record is signed at the same moment a relief inspection is signed
- **Then** the first yields one locked record (replays 409 `record_locked`); in the race the outcome follows the order of the database commits and both orders are covered (each refusal or acceptance cites the currency read at signing); NC1 (Alpha reads RC-204's inspection, 200), NC2 (Bravo reads, 404)

## Deferred

A whole-appliance relief pause (ruling for Owner, needs counsel); automatic restoration of a paused schedule (not needed: nothing pauses); the text of the covered portion beyond the coupling note.
