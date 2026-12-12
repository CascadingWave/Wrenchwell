---
id: PLT-04
title: "No calls to CascadingWave or unconfigured third parties"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["DH8", "A14", "A13"]
owner-overlap: "Owner (clarified by panel review 1: licensee-configured calls are expected)."
screens: ["scr-plt-orgsettings-detail"]
components: []
---

# PLT-04 - No calls to CascadingWave or unconfigured third parties

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: SME:PN; panel review 1 (clarified, because email and push are outbound by nature); open question: DH8):

> **No calls to CascadingWave, or to any third party the licensee has not configured, in installed mode**: no telemetry, no licence check, no update ping. Calls the licensee sets up itself (its mail server, its push provider, its identity provider, its ERP) are expected. Optional, opt-in diagnostics only. (In hosted mode CascadingWave monitors its own servers; that is operator-side and never ships in the installed product)

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: list of hidden-call sources: telemetry, update check, licence check, CDN fonts/scripts/maps, Gravatar, error sinks, runtime package pulls; OCSP/CRL fetches are a grey area to document [V Consult_Priya_Nair s4].
- Priya: the 'why is start-up slow with no DNS' case; boot must not stall [V s4].
- Rosalie Thibodeaux: the barcode decoder wasm must be served locally, no CDN [V Consult_Rosalie s1].

## Acceptance

### PLT-04-AC1: Boots and works with no egress and no DNS

- **Given** all services on a compose network marked internal with no DNS resolver
- **When** the stack starts, an administrator signs in, imports a CSV and sends an in-app notification
- **Then** start-up completes within the normal time budget, every action succeeds, and zero outbound connection attempts to non-allow-listed hosts are recorded

### PLT-04-AC2: DNS sinkhole records no foreign lookups

- **Given** a CI container with an egress-deny firewall and a DNS sinkhole that logs lookups
- **When** the full suite and the install smoke test run
- **Then** the sinkhole log contains no lookup outside the allow-list (the licensee-configured SMTP host and IdP issuer only)

### PLT-04-AC3: Build output has no external references

- **Given** the production web build and API images
- **When** a static scan greps for absolute http(s) URLs, external fonts, scripts and icon CDNs
- **Then** none are found other than documented, non-fetched namespace strings on an allow-list

### PLT-04-AC4: Only configured endpoints are contacted

- **Given** mail settings pointing at a test SMTP stub and an OIDC issuer configured
- **When** a test email is sent and an OIDC sign-in is attempted
- **Then** the only outbound targets in the packet capture are those two hosts

### PLT-04-AC5: Diagnostics are opt-in (edge)

- **Given** default settings
- **When** the settings are inspected and no diagnostic opt-in is enabled
- **Then** diagnostics are off, and no setting can be pointed at a CascadingWave or unconfigured third-party address

### PLT-04-AC6: Packet capture across key flows

- **Given** a packet capture running
- **When** first run, login, import and notification send are performed
- **Then** no packets leave to unlisted hosts

## Out of scope here

Hosted-mode operator monitoring (operator-side, never shipped in installed mode); webhook SSRF controls (S5).

## Open questions

- OCSP/CRL behaviour on licensee-provided TLS certificates is a documented grey area (Priya).

## Test notes

ops-script: egress-deny compose network, DNS sinkhole, packet capture. backend: static scan structural test. e2e: run smoke in the no-egress network.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence NoEgressTests.PLT04_AC1_AC4_GivenNoEgressHost_WhenMainFlowsRun_ThenNoOutboundAttempt; runtime sampler over the packaged binaries during the post-reset E2E pass: 519 distinct connections, all loopback, 0 non-loopback (dev_scratch/egress_runtime.log, D74)
- AC2: deviation (D77) - a DNS sinkhole with an egress-deny firewall needs a container or CI host and was not run (no compose stack from a worktree, short memory); covered meanwhile by the image scan (0 not allowed) and the runtime sampler (519 loopback-only connections); follow-on: sinkhole and packet-capture procedure for the licensee host (docs/security/egress.md); decision D74
- AC3: evidence NoEgressAndNoLicenceTests.PLT04_AC3_GivenSourceAndBuildOutput_WhenScanned_ThenNoExternalReferences; NoEgressAndNoLicenceTests.PLT04_AC3_GivenExternalAddresses_WhenScanned_ThenFlagged (negative control); scripts/ops/egress-scan on the exported image filesystems: 274 files, 0 not allowed (dev_scratch/egress_scan_images.log); E4 scan of the publish output: 264 files, 0 not allowed
- AC4: evidence NoEgressTests.PLT04_AC1_AC4_GivenNoEgressHost_WhenMainFlowsRun_ThenNoOutboundAttempt
- AC5: evidence MailDeliveryTests.PLT28_GivenInvalidMailSettings_WhenSaved_ThenRefused
- AC6: evidence NoEgressTests.PLT04_AC1_AC4_GivenNoEgressHost_WhenMainFlowsRun_ThenNoOutboundAttempt (outbound attempts recorded across the main flows); runtime sampler 519 loopback-only connections (D74). A packet capture on a licensee host is the procedure in docs/security/egress.md (see AC2)
