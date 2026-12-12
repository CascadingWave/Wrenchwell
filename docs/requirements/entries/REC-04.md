---
id: REC-04
title: "Pack off and level change behaviour"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R1"
status: Resolved
source: "F3 file row REC-04; grounding G1 (REC-04, suspected defect 1); Addendum PD1"
tag: PARTIAL
decisions: ["PD1", "PD7", "PD3", "PD29 (pack-off blockers, later rounds extend)", "AM-09", "Run 9 PEN-52"]
owner-overlap: "REC-01 (switch), REC-14 (as-signed after switch-off), REC-12 (verify after switch-off), REC-10, food pack-off (R8)"
screens: ["packs switch dialog (existing)"]
components: ["RecordSignatureService.LiveAsync (requirePackOn: false)", "RegulatedLevelPendingBlocker", "PendingSignatureBlocker (existing)", "GET /packs/{id}/switch-blockers offStatements"]
---

# REC-04 - Pack off and level change behaviour

## Requirement

**Pack off and level change behaviour.** The pack cannot be switched off for a site while records at Part 11 style level are awaiting a required signature there, until each is signed, cancelled with a reason, or reassigned; the refusal lists them. After it is off, retained records stay readable, exportable, under retention, and still show their signature manifestations (PLT-12). Stricter credential behaviours stop applying only to new signings, and the screen says so before the switch is confirmed. Priority: Must (Pack-1). Acceptance (F3): one record awaiting a Part 11 style signature blocks the switch with the list; after the switch, an old signed record still shows name, date, time and meaning and still verifies (REC-12).

## Grounding

Tag: PARTIAL, with one defect found by reading. Re-verified on main 6bc2978c.

- Blocker: `PendingSignatureBlocker` lists an open pack record of a type of the pack whose required slot has no signature on the current version (`Retention/R7PackRecordHooks.cs:18-40`, keyed on `t.pack_code = <pack>`); counted not listed for an external account (`Config/PackSwitchService.cs:218-230`, per grounding, not re-read); registered at `Hosting/R7Registration.cs:49-53`.
- Records stay readable: `ListAsync`, `SlotsAsync` and the print pass `requirePackOn: false` (`Retention/RecordSigning.cs:634,645,671`).
- DEFECT D1: `LiveAsync` calls `records.VisibleAsync(recordId, track: false, ct)` (`RecordSigning.cs:844`), whose default is `requirePackOn: true` (`Retention/PackRecordService.cs:1579`). Verify and as-signed answer 404 once the owning pack is off.
- GAP: no record type has `pack_code = regulated_records`, so a switch-off of that pack finds nothing; work-order closeouts awaiting a signature are not blockers; the "screen says so" sentence exists only for switch-on (`PackSwitchService.cs:72-80`).

## Design

- Fix D1: `requirePackOn: false` at `RecordSigning.cs:844`. Every visibility check inside `VisibleAsync` stays (hidden type, other site, external account, other organization all answer the same 404).
- `RegulatedLevelPendingBlocker` (registered beside the others): for `regulated_records` only, returns `PendingSignature` items for an open pack record of any pack whose type's current level is `part11` and that has a required slot unsigned at the current version, and for `app.work_order_closeout` rows in state `awaiting_verification` whose `work_order` level is `part11`. Reads only; listed only to callers who can see the site and the record type; counted for external accounts.
- `GET /packs/{id}/switch-blockers` gains additive `offStatements` (notice statements of group `switch_off`), shown by the existing confirm dialog before the confirm button.
- Stricter behaviours stop for new signings only (nothing reads the switch for existing signing; PD1).

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Records lens (Walter Fontaine persona): "retained records stay readable and still verify" is the part an inspector tests months later [SME]. Platform lens (Priya Nair persona): a switch-off must never strand old signatures; the 404 on verify is exactly that failure.

## Acceptance

### REC-04-AC1: after the switch-off an old signed record still shows its signature and verifies (red first, defect D1)
- **Given** Alpha with fixture pack `rr_test` on, record `RR-1` fully signed by Dana Ortiz (slot 1), no other open record, Mara Quinn with `configuration.edit` and Sam Reyes with `audit.view`
- **When** Mara switches the pack off, then Sam posts `POST /record-signatures/{id}/verify` and reads `GET /record-signatures/{id}/as-signed` and the signature list
- **Then** the list shows Dana's printed name, time and meaning, verify answers 200 `verified`, as-signed answers 200 with the stored content; today verify and as-signed answer 404

### REC-04-AC2: an open Part 11 record blocks the switch-off with the list; a simple one does not (negative control)
- **Given** `regulated_records` on, type `work_order` at `part11`, a pack record of type `rr_test_inspection` at `part11` with slot 2 unsigned, and a second record of a type at `simple` with a required slot unsigned
- **When** Mara asks for the switch-blockers and then tries to switch `regulated_records` off
- **Then** the refusal lists the part11 record and the closeout awaiting verification with counts, does not list the simple one, names the `offStatements`, and nothing is switched

### REC-04-AC3: visibility of the list and of the old signature
- **Given** a blocking record of a type hidden from Ravi Menon (scoped to Plant 2) and an external account with `configuration.edit`
- **When** each asks for the blockers, and each reads an old record's verify after the switch-off
- **Then** Ravi and the external account see counts and no item; verify of a record at a site Ravi cannot see answers the same 404 as a random id

### REC-04-AC4: cross-organization and concurrency
- **Given** Alpha's blocking record and Bravo's administrator Nadia Cole
- **When** Nadia asks for Alpha's pack blockers by id, and two switch changes of one pack arrive at once
- **Then** Nadia sees none of Alpha's records (counts for Bravo only); the second switch change waits on the advisory lock and sees the first (one pack_switch row, one audit row)

### REC-04-AC5: signing a blocking record clears the block
- **Given** the blocking record of AC2
- **When** Lena Park signs the last required slot and Mara retries the switch-off
- **Then** the blocker no longer lists it, the switch-off succeeds with the reason audited, and the signature verifies afterwards

## Resolution (Run 15 R1)
Resolved in the Run 15 R1 commit on feature/20261129-wrenchwell-run15 (see Podium-ModuleStatus.md / dev_status R1 STOP IDLE for the sha); evidence: tests REC04_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
