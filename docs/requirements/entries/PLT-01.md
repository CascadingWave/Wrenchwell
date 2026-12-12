---
id: PLT-01
title: "Two deployment modes from one codebase"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["DH1", "DH10", "A1", "A18", "A19"]
owner-overlap: "Owner. PLT-09 and PLT-43 supply the multi-tenant design; PLT-02/03 supply upgrade and backup."
screens: ["scr-plt-about", "scr-plt-opsregister-list"]
components: []
---

# PLT-01 - Two deployment modes from one codebase

## Requirement

Verbatim from the Module H table (priority column: Must (1a for the packaging and the multi-tenant design; the hosted service itself starts after the product is built); source: HO; DEC DH1; SME:PN; open question: DH1, DH10):

> **Two deployment modes from one codebase** (updated 2026-10-30): (a) **installed and operated by the licensee**: packaged containerized services, configuration by file or environment, health checks and logs, documented for the licensee's IT team; (b) **hosted and operated by CascadingWave when a client asks**, on the same multi-tenant platform (see H8)

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: licensee IT must install from a compose set, preflight script and install.md without reading source [V Consult_Priya_Nair s3]; offline image tarball so no registry pull is needed (ties to PLT-04) [SME].
- Priya: the hosted service itself starts after the product is built (DH10), so S1 verifies the packaging and the multi-tenant design only [V H-platform PLT-01].
- Rosalie Thibodeaux: camera scanning needs HTTPS, so the install must include a TLS-terminating reverse proxy (certificate supplied or self-signed) [V arch_decisions_brief amendments; Consult_Rosalie s1].

## Acceptance

### PLT-01-AC1: Clean install from the package

- **Given** a clean host with only the container runtime and the licensee package (compose set, env.example, install document)
- **When** the licensee IT person runs the preflight script and then the documented start command
- **Then** the database, API, worker and web services start from configuration only, /health/live and /health/ready return healthy, logs go to stdout as JSON, and the first-run bootstrap creates one administrator via a one-time local token

### PLT-01-AC2: Preflight catches a bad host

- **Given** a host with the API port already in use, or a clock more than the stated tolerance off, or no TLS certificate configured
- **When** preflight runs
- **Then** it fails with a message naming the problem and the fix, and the services are not started

### PLT-01-AC3: Same codebase, two modes

- **Given** the same build artifacts started once with deployment mode set to licensee-operated and once to hosted
- **When** a signed-in user opens About
- **Then** the mode is shown correctly in each case, and a code or image diff check shows no mode-specific binary (only configuration differs)

### PLT-01-AC4: Secrets are not baked in

- **Given** the built images and the compose files
- **When** they are scanned for passwords, keys and connection strings
- **Then** none are found; secrets come from files or environment at start

### PLT-01-AC5: Hosted-only features absent when installed (edge)

- **Given** an installed-mode deployment
- **When** the operator console, support-grant and cross-tenant monitoring routes are requested
- **Then** they are not exposed (404) unless the deployment is configured as hosted

## Out of scope here

The hosted service operation, pricing and service terms (DH10); native mobile; custom domain.

## Open questions

- Is TLS guaranteed at licensee installs, or must the installer generate a self-signed certificate by default? (Rosalie open question) [V Consult_Rosalie].

## Test notes

ops-script: preflight and install smoke on a clean VM or container host. api: health endpoints. e2e: About shows mode.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: deviation (D77) - a clean install by `docker compose up` on a clean host was not run: the run rules forbid it from a worktree and host memory was short; images were built (wrenchwell/api, worker, web 1.0.0-run1), `docker compose config` validated, preflight walked (E4) and the packaged binaries run on the host for the no-egress proof; follow-on: clean-host install walk with the built images per docs/install/README.md before the first licensee delivery; decision D74
- AC2: evidence walk record E4 (scripts/ops/preflight.sh with the HTTPS port in use, no certificate files and images not loaded: each FAIL line names the problem and the fix, exit 1, PREFLIGHT FAILED, nothing started; with a valid test certificate and a free port the certificate checks pass)
- AC3: evidence OperationsTests.PLT05_AC1_PLT42_AC1_GivenAnyUser_WhenAboutOpened_ThenIdentityShownWithoutLicenceFields (About shows the deployment mode); R6fSecretsAndSignInTests.R6f_F11_GivenHostedOrganization_WhenProviderPointsAtPrivateAddress_ThenRefusedWithoutOutboundCall (same binaries, behaviour switched by the mode setting only); one publish output copied into the images (status file 06:22). Not shown side by side: About in hosted mode and an image diff (the hosted service starts after the product is built, entry priority text)
- AC4: evidence deploy/compose.yaml and deploy/env.example (no secret values; secrets are files under WW_SECRETS_DIR mounted read-only at /run/secrets and read through *_FILE settings, D03); static scan of the exported image filesystems (scripts/ops/egress-scan: 274 files, 0 not allowed, packaging lint OK; dev_scratch/egress_scan_images.log); images ship without .pdb symbols. Note: the image scan checks addresses and packaging; no separate password/key pattern scan was recorded
- AC5: evidence OperatorRealmTests.PLT43_AC8_GivenInstalledModeConfiguration_WhenConsoleRequested_ThenDisabledOrBootstrapOnly (operator console routes, including the tenants list, answer 404 when the console is disabled by configuration)
