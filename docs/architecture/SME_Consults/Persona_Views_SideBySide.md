# Persona views side by side - Run 1 Stage 2 (AI lenses, not experts; no legal or compliance sign-off)

> **Run 19 pointer (2026-12-10):** advice record from Run 1, kept as written. Re-read in Run 19: three rulings were overtaken by later runs: SAML is built (it said deferred), offline writes are built (Run 8 queue), and only the PasswordHasher of ASP.NET Core Identity is used (no IIdentityService); see Wrenchwell_Technical_Architecture_v3.html chapters 7 and 15. Current set: [README](../README.md).
Recorded 2026-10-30 by the orchestrator session. Full consults: Consult_Priya_Nair.md, Consult_Walter_Fontaine.md, Consult_Anil_Raman.md, Consult_Rosalie_Thibodeaux.md. Consults ran in parallel, not chained (deviation recorded).

| Topic | Priya (platform) | Walter (records) | Anil (assets) | Rosalie (field) | Orchestrator ruling |
|---|---|---|---|---|---|
| Tenant key name | Settle tenant vs org naming | - | - | - | org_id is the tenant; business units are sites |
| Identity | ASP.NET Core Identity behind an interface; FIDO2 and OIDC libs; reject Keycloak and fully custom | Users deactivated, role history with dates, no self-grant, last-admin protection | - | Operator/driver PIN login conflicts with MFA | ASP.NET Core Identity core behind IIdentityService; OIDC built; SAML deferred; PLT-53 exempt from MFA by design, reversible |
| Audit hash chain | Cost concern (expected) | Per-org chain, daily sealed head; batch seal if vetoed | - | - | Per-org chain kept; same-transaction write; DBA-tamper gap stated |
| Hierarchy | - | - | Adjacency + closure table | Location tree is 6 taps; want 4 or fewer | Adjacency + closure; remember-last-location and search in UI |
| Offline | - | - | - | Online-only plus manifest and read-only last-viewed cache | Online-only; manifest and cache as Should-follow; no offline writes |
| Strict vs fast data entry | - | - | Strict, reasons, prompts | Taps, gloves, no signal | One-tap picklists; warnings never block in the field; strict checks in admin and import (Anil's proposal) |
| Tag uniqueness | - | - | Unique per org among non-retired, history kept | Blocked per site, warned elsewhere | Per org among non-retired assets (Anil); duplicates warn on near matches |
| Retention after expiry | - | Mark eligible, keep; purge needs approved policy | - | - | As Walter |
| PWA | - | - | - | Manifest + shell cache | Adopted as Should-follow |
| Operator access to audit | Operator no tenant data | Wants stated | - | - | Operator role has no grants on tenant or audit tables; support grant is S-later |
Open questions carried: which label printers licensees own; TLS guaranteed at installs (decision: installer terminates TLS); who owns real-device scan matrix (Developer documents a matrix; no devices here, recorded as not walked).

## Starter tasks (Wrenchwell_SME_Agent_Prompt.md)
1 and 2 (exceptions, PM): reviewed only for foundation hooks by the consults; full run belongs to S2/S3 Stage 2 (reason: items not in S1). 3 (closeout, return-to-service, retention, signature levels): retention covered by Walter; closeout/signatures S2. 4 (permits, D2a): S2. 5 and 6 (HVAC, Fleet packs): pack runs. 7 (practitioner scripts): deferred; P11 says no human conversations until a demo exists.
