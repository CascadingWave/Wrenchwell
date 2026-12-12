---
id: REC-02
title: "Pack content is data, with version, citation and effective date; a signature records the content version"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R1"
status: Resolved
source: "F3 file row REC-02; grounding G1 (REC-02); Addendum PD4, PD6"
tag: PARTIAL
decisions: ["PD4", "PD6", "PD1", "RD2", "Run 12 S2 (signed content import, PLT-37)", "D33"]
owner-overlap: "REC-01 (the content file), REC-05 (label snapshot, same migration), REC-08 (meaning data), REC-09 (statement item), REC-03 (suggestions item), REC-48 (customer statement text, R4)"
screens: ["pack signature views (version shown beside the signature)"]
components: ["M264 content_version_id (record_signature, signature)", "PackContentPins.InForceVersionAsync", "manifest keys signing_statements and signature_level_suggestions", "PackLoaderContracts.Added and CitedKeys", "audit payload content_version"]
---

# REC-02 - Pack content is data

## Requirement

**Pack content is data.** The signature meaning list, signing statement default text, credential policy defaults, record type definitions, sequence rules and validation package templates each carry a version, a source citation (for example "21 CFR 11.50(a)(3)") and an effective date, and update without a code release. A signature records the content version it was made under. Installed mode imports a signed content file (PLT-37). Priority: Must (Pack-1). Source: PLT-37; PLT-36; SME:PN. Acceptance (F3): an update that changes a citation or default creates a new version; earlier versions stay; a signature made under version 1 still shows version 1 after version 2 goes live.

## Grounding

Tag: PARTIAL. Re-verified on main 6bc2978c.

- Versioned content with version, citation, effective dates and status exists (`platform.pack_content_version`; the switch pins the version in force: `Data/PackContentPins.cs:26-50`); update without a release is the loader and adopt service; installed-mode signed import is Run 12 S2 (`Packs.Contracts/PackLoaderContracts.cs`, `SignedPackVerifier`; not re-read beyond the type).
- Meanings, slot rules, identity methods are manifest keys materialized at switch-on (`Retention/PackContentMaterializer.cs:119-125`).
- GAP: a signature records no content version: `app.record_signature` has no such column (`M089:152-174`, `M095:452-466`); neither has `app.signature`. The slot rule id gives an indirect answer for pack records only.

## Design

- M264 adds nullable `content_version_id uuid` (FK to `platform.pack_content_version (id)`) to `app.record_signature` and `app.signature`; written at insert only; the frozen triggers refuse any later change.
- Value: pack-owned record type = the owning pack's version in force at the site (`PackContentPins.InForceVersionAsync`); a core subject = the in-force `regulated_records` version when the pack is on at the site, else null. A service check, not the FK, proves the version belongs to a pack switched on for the caller's organization; a client never supplies the id.
- Audit payloads of the signing events gain `content_version` (id and number).
- New manifest keys `signing_statements` and `signature_level_suggestions` (cited keys, validated, content-held) carry the statement default and the level suggestions with version, citation and effective date.
- No backfill: rows signed before M264 show no content version (frozen table); the view says so.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Platform lens (Priya Nair persona): the version must be on the row, never inferred from dates [SME]. Records lens (Walter Fontaine persona): "which text was in force when she signed" is the inspector's question [SME]. Counsel decides what the citations should be (F3 open items); they are data.

## Acceptance

### REC-02-AC1: a signature carries the content version it was made under
- **Given** Alpha has the fixture pack `rr_test` on with content version 1 pinned, a record `RR-1` with slot 1 and Dana Ortiz as the slot signer
- **When** Dana signs slot 1, then Mara adopts content version 2 (later effective date) and Dana signs slot 1 of a second record `RR-2`
- **Then** the row of `RR-1` shows `content_version_id` of version 1 and the row of `RR-2` shows version 2 (read from the column), the audit payloads carry both numbers, and the view of `RR-1` still shows version 1

### REC-02-AC2: a core subject keeps null when the pack is off; a direct update is refused (negative controls)
- **Given** a work-order step signed with `regulated_records` off, and the version-1 signature row of `RR-1`
- **When** the owner-context harness tries `UPDATE app.record_signature SET content_version_id = <v2 id>` and a DELETE
- **Then** the step signature shows `content_version_id` null, the UPDATE is refused WW001 and the DELETE 42501 (no grant); no signature row changed

### REC-02-AC3: a version of a pack never switched on is not accepted, across organizations
- **Given** organization Bravo has the fixture pack off, and Alpha's v2 id is known to a hostile caller of Bravo
- **When** a Bravo signing runs in a harness that forces Alpha's version id into the insert
- **Then** the service check refuses the insert (nothing written) and Bravo's own signatures carry only Bravo's pins; a content version of Alpha is never read by Bravo (the platform row is read through the pin of the caller's own switch only)

### REC-02-AC4: content items carry citation, version and date, and the loader refuses a bad file
- **Given** a content file with `signing_statements` item `default` version 1 with no `citation`, and another with `text_status` "supplied" and no `body`
- **When** each is loaded
- **Then** both are refused with every problem listed at once and nothing is written; a corrected version 2 loads, version 1 stays, and the same version number with different content is refused (same version, another hash)

## Resolution (Run 15 R1)
Resolved in the Run 15 R1 commit on feature/20261129-wrenchwell-run15 (see Podium-ModuleStatus.md / dev_status R1 STOP IDLE for the sha); evidence: tests REC02_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
