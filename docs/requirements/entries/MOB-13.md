---
id: MOB-13
title: "Voice notes converted to text (deferred: cannot be verified without a device)"
module: "Mobile and offline (MOB) - device features"
priority: Should
phase: run8
slice: "WS-D"
status: Deferred
reason: "Not built in Run 8 (trigger spec R5 row: DEFERRED, no build; the first Should cut under D43, R8-60, R8-69). Where speech-to-text would run is decided (D22: on the device through the platform recognizer, labelled in the app, no audio leaves the device, audio not kept after conversion), but the recognizer cannot be verified on this Windows machine without a device. No speech interface or stub exists in mobile/ (corrected K8-67 (11); the earlier text said the interface was built): notes are typed only and no microphone permission is declared. Voice notes on a real device is an owed manual check at Gate 5."
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 33 (MOB-13); Addendum D22, M18; Business_Requirements MOB-13, AIF-13; Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-13 (Module E); owner of voice capture is AIF-13."
decisions: ["Addendum D22", "Addendum D43", "R8-60"]
owner-overlap: "AIF-13"
screens: []
components: []
---

# MOB-13 - Voice notes converted to text (deferred: cannot be verified without a device)

## Requirement

Full source text (MOB-13, cmms-business-requirements-E-mobile-and-offline.md line 33): "**Voice notes converted to text.** The owner of voice and notes capture is **AIF-13**; this row is the mobile entry point and defers to it. Before 1b design, the row **states where speech-to-text runs** (on the device, on the licensee's server, or at a provider the licensee configures) and says so in the app; in installed mode no audio leaves the licensee's environment unless the licensee configured a provider (PLT-04); whether audio is kept after conversion is stated. **1a behavior:** none (typed notes)"

Decision D22: on-device platform recognizer only; the app says "Converted on this device. No audio leaves your phone"; audio is deleted after conversion. Only typed notes exist in Run 8; no speech interface was built (K8-67 (11)). Ruling R8-60: the spike result and the owed manual check are listed at Gate 5.

Screens: none (server or process work). Round R5, workstream D.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair [SME]: no audio may leave the device in installed mode (PLT-04).

## Reason deferred

Not built in Run 8 (trigger spec R5 row: DEFERRED, no build; the first Should cut under D43, R8-60, R8-69). Where speech-to-text would run is decided (D22: on the device through the platform recognizer, labelled in the app, no audio leaves the device, audio not kept after conversion), but the recognizer cannot be verified on this Windows machine without a device. No speech interface or stub exists in mobile/ (corrected K8-67 (11); the earlier text said the interface was built): notes are typed only and no microphone permission is declared. Voice notes on a real device is an owed manual check at Gate 5.

## Acceptance

### MOB-13-AC1: Interface present, feature off

- **Given** the app
- **When** the notes screen is opened
- **Then** typed notes work and no microphone permission is requested

### MOB-13-AC2: Owed check recorded

- **Given** the Gate 5 package
- **When** it is read
- **Then** it lists "voice notes on a real device" as an owed manual check with the decision text

## Out of scope here

Everything else about voice (later).

## Test notes

unit: interface stub.
