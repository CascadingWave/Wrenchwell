---
id: FDA-47
title: "Performer identity and signature level"
module: "Pack D Food F2 (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R8"
status: Resolved
source: "F2 row FDA-47; grounding G5 (FDA-47); Addendum PD1, PD5, PD8 (context); spec R8 4.1"
tag: REUSE
decisions: ["PD1","PD5","D12","FD3","PEN-19","Run 9 level change approval"]
owner-overlap: "FDA-46, FDA-48, FDA-56; REC-03 and REC-15..16 (the Part 11 style ceremony of the Regulated records pack)"
screens: ["admin/record-types/:code/level", "food/records/:type/:id (print)"]
components: ["RecordTypeSignatureLevel (as built)","PackRecordLevels.SaveAsync","signature_level simple on every Food type","food.show_initials setting","PackRecordPrintService initials render"]
---

# FDA-47 - Performer identity and signature level

## Requirement

Each pack record stores who did the activity (name, and initials as a display option). The default signature level is simple (logged-in user; name, time and meaning). A customer may set a pack record type to Part 11 style if its counsel says the record is also subject to Part 11. Acceptance (F2): changing the level on a record type is audited and applies to new records only. Priority: Must (Pack-1). Source: 21 CFR 117.305(f)(3), 117.305(g) (citation only); D12, WOM-51. Open: Q10 (counsel).

## Grounding

- Level save: person only, effective date today or later, lowering needs a second approval, audited `LevelSet` or `LevelProposed` (`Retention/PackRecordLevels.cs:44-80`, re-read). The level in force at SIGNING time applies, so a record created before an effective date but signed after it takes the new level (differs from the F2 wording, RC1).
- Printed name as of signing is stored on the signature; a deactivated user keeps the historical name (`PackRecordPrintService.cs:58`, re-read).
- No initials field exists on a user. Not found by grep (grounding).

## Design

- Every Food record type ships `signature_level: simple`; the structural test (spec 3.1.1) fails a type without it.
- No new level code. The row wording "applies to new records only" is amended to "applies to signatures made on or after the effective date; a signature keeps the level it was made under" (RC1, ruling for Owner).
- Initials display option: setting `food.show_initials` (default false); when on, the print view shows the initials derived at render from the stored printed name (first letter of the first given name and of the family name, upper case) beside the full name; never stored, never replaces the name (RC7).
- A Food type switched to `part11` uses the ceremony of the Regulated records pack (PD1); the level screen says so; the Food pack does not state when Part 11 applies (counsel, Q10).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Records lens (Walter Fontaine persona): do not push Part 11 on a food customer; keep the simple default and a switch, and say the choice is counsel's [SME]. Floor lens (Rosalie Thibodeaux persona): initials are a display convenience, not a second identity [SME]. A deactivated user's name stays on the record (Walter).

## Acceptance

### FDA-47-AC1: level change is audited and not retroactive
- **Given** Cedar Valley Foods (organization Alpha, synthetic), site Plant 1 (America/Chicago), the Food pack on, record type fda_corrective_action at `simple`, a record signed on 2027-03-01 by Aisha Khan, and Elena Ruiz (Administrator)
- **When** Elena saves level `part11` effective 2027-03-10 with a reason
- **Then** one `LevelSet` or `LevelProposed` audit row names the type, old and new level and the effective date; the signature of 2027-03-01 still reads `simple`; a record signed on 2027-03-11 reads `part11` and uses the ceremony of the Regulated records pack

### FDA-47-AC2: lowering needs a second person (negative)
- **Given** type at `part11`, Elena the only proposer, Sam Ortega a second administrator
- **When** Elena saves `simple` effective tomorrow, then tries to approve her own proposal
- **Then** the save is stored as a proposal (not in force), her own approval is refused, and after Sam approves the level is in force from the effective date with both people on the audit rows

### FDA-47-AC3: only a person changes the level (negative)
- **Given** an API key, an automation rule, an import batch and a sync caller each acting for Alpha
- **When** each saves a signature level
- **Then** every call is 403 `pack_record_actor_not_allowed` (`PackRecordCodes`), nothing is stored, and no approval queue entry exists

### FDA-47-AC4: performer name survives deactivation; initials option
- **Given** Tom Becker signed a record and was deactivated the next month, `food.show_initials` on
- **When** Aisha opens the print view of the record
- **Then** the print shows "Tom Becker" as the printed name as of signing, the initials "TB" beside it, the signing time, and the level; with the setting off no initials show

### FDA-47-AC5: cross-organization level row
- **Given** Alpha's level row and Nadia Cole (Administrator of organization Bravo) with the same record type code
- **When** Nadia reads and saves a level for Alpha's type, then reads her own
- **Then** Alpha's type is not found for her (404, same body as unknown) and her own level is unaffected; control: Elena reads Alpha's rows, 200

## Resolution (Run 15 R8)
Resolved in the Run 15 R8 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R8 STOP IDLE); evidence: tests FDA47_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
