---
id: WOM-57
title: "Comments with photos and files, one comment service"
module: "Work orders (WOM), Module J"
priority: Should
phase: run3
slice: S2
status: Closed
resolution: "R5 (R5a code 0d5f323; R5b tests fadf3ad; R5b code and R5 close commit); full suite 3465/3465 (unit 1289, structural 161, integration 2015 incl. Run3 1097), frontend 710/710, E2E 144 on a fresh database (run3-r5a and run3-r5b green), 0 failed requests on 27 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3 s2_rows.md WOM-57; cmms-business-requirements-J-competitive-gap-additions.md line 17; Architecture Addendum v1 D11; grounding_B2.md section 4; round R5"
parent: "Roadmap E4 (comments and @mentions on requests, work orders and assets). WRQ-06 fallback note is superseded here (ruling R-18)."
decisions: ["D11", "DS3", "PR03 2.1", "R-9", "R-18"]
owner-overlap: "WOM-57 owns the comment aggregate and thread; WOM-58 mentions, WOM-59 integrity, WOM-60 visibility, WOM-64 sealed-record comments; WOM-23 owns order attachments; E4-COMMENTS owns the request side"
screens: ["scr-cmt-thread", "scr-wom-detail", "scr-wom-execute"]
components: []
---

# WOM-57 - Comments with photos and attachments

## Requirement

Source row text (grounding_B1.md, WOM-57): "Users can add comments with photos and file attachments on requests, work orders and assets, shown in time order. Attachments go through the file service with size and type limits. Acceptance: a comment with a photo can be posted from a phone in no more than 3 taps; a half-typed comment is kept if the connection is lost. Built as one comment service that other record types can adopt later. Fallback: until WOM-57 ships, WRQ-06 uses a simple request-reply note (stays Should; not raised to Must)". Priority Should, phase 1a-S, evidence CR-01; Limble, MaintainX [V]; PR02 Rosalie, Priya, Gwendolyn; PR03 2.1.

Reuse status: NET-NEW `comment` aggregate with `comment_attachment` links (grounding_A section 1 and 7: found by comment, mention, @: nothing). The subject type is a registry value (request, work_order; asset reserved) so other records adopt it without rework. REUSE: `Modules.Files/FileService.cs` for attachments (limits 25 MiB, PDF/PNG/JPEG), `IAuditWriter` (`Modules.Audit/AuditWriter.cs`), `INotifier` (`Notifications.Contracts`), `X-Client-Operation-Id` idempotency, session-scoped draft store (`core/drafts.ts`, `shell/restore-form.ts`). Ruling R-9: Run 3 wires requests and work orders only; asset comments are deferred. Ruling R-18: the WRQ-06 request-reply note is not built; the comment thread is used.

Screens: scr-cmt-thread (one comment panel, shown inside request and work order detail). Permission area: comments (view, create, edit, administer, plus comments.administer), evaluated with the permission to view the subject record at its site.

Decision: comments are plain text with a length cap (default 4000 characters, admin-visible), no markup. Decision: time order is oldest first with the composer pinned at the bottom on the phone.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: gloves, one hand, dead zones; a comment with a photo in no more than three taps, a half-typed comment kept on connection loss [V grounding_B1 WOM-57].
- Marcus Delacroix [SME]: comments replace side-channel texts only if findable from the order [V grounding_B1].
- Priya Nair [SME]: attachments go through the same file service limits; no antivirus in this release [V grounding_A section 6].
- Walter Fontaine [INF]: a comment never replaces a structured field (status, reason for delay, failure code) (Module J boundary line 24, from grounding_B2).
- Comment text is untrusted content and shown escaped [INF].

## Acceptance

### WOM-57-AC1: Three taps with a photo (phone, 320 px)

- **Given** a technician on a 320 px screen on a work order they can view
- **When** they type a note, attach one photo and tap Post
- **Then** the comment appears at the end of the thread in time order within three taps from the comment box, the photo is stored through the file service, and one audit event comments.comment.posted is written

### WOM-57-AC2: Half-typed comment survives a lost connection

- **Given** a user with text typed and the connection lost
- **When** they tap Post
- **Then** the screen says 'Not saved, no connection' with Retry, the text is kept (and restored after a reload with 'draft restored'), no success message shows, and after the retry exactly one comment exists

### WOM-57-AC3: Permission and tenant isolation (negative)

- **Given** a user without comments.create, a Read-only/Auditor, and a user of organization B
- **When** each tries to post, and organization B requests the thread by subject id
- **Then** the first two are refused (403, composer absent or disabled with reason), organization B gets 404 with no hint, and a user who cannot view the record cannot read its comments

### WOM-57-AC4: File refused by the service

- **Given** a 26 MiB file or an executable renamed .jpg attached to a comment
- **When** the user posts
- **Then** the attachment is refused with the specific message, the comment text is not lost, and nothing is stored for the refused file

### WOM-57-AC5: Findable from the order (SME edge)

- **Given** comments on a work order
- **When** the order is opened from scr-wom-detail
- **Then** the thread shows all visible-to-the-viewer comments in time order with author, time and an attachment count, and the same thread appears when the order is reached from its QR link or the asset history

## Out of scope here

Asset comments (R-9), the WRQ-06 fallback note (R-18), AI summaries, rich text, threads inside comments.

## Open questions

- Length cap for a comment (lean 4000 characters).

## Test notes

backend: comment service rules, file service reuse. api: 403/404. isolation: `comment` isolation class with negative control. e2e (@phone): post with a photo in three taps; draft restore.
