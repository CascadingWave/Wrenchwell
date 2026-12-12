# Run 19 R3: writes docs/architecture/Wrenchwell_Architecture_Diagram_v3.html (hand-drawn SVG from code reads; F2045).
# Usage (repository root): python docs/architecture/tools/diagram-v3/gen_diagram_v3.py
# The drawn facts are typed here by hand from code reads; their sources are listed in the page's agreement table.
import html, re, os
ARCH = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..'))
OUT = os.path.join(ARCH, 'Wrenchwell_Architecture_Diagram_v3.html')
V2 = os.path.join(ARCH, 'Wrenchwell_Architecture_Diagram_v2.html')
css = re.search(r'<style>[\s\S]*?</style>', open(V2, encoding='utf-8').read()).group(0)

# palette (v2): pastel fills, dark lettering
LAV, LAVD, BLUE, BLUED, GREEN, GREEND, AMB, AMBD, RED, REDD, GREY, GREYD, TINT, LINE = (
    '#C7C4F0', '#2A2970', '#DCEAFB', '#17497F', '#DDF3E4', '#14532D', '#FFF0D1', '#6B3A00', '#FBDDDA', '#7A1712', '#ECECF3', '#3C3C52', '#F1F0FB', '#6E6C9A')
INK = {LAV: LAVD, BLUE: BLUED, GREEN: GREEND, AMB: AMBD, RED: REDD, GREY: GREYD, TINT: LAVD, '#FFFFFF': LAVD}
e = html.escape

def box(x, y, w, h, fill, lines, size=13, bold_first=True, dash=False, align='middle'):
    ink = INK.get(fill, LAVD)
    for _t in lines:
        if len(_t) * size * 0.53 > w - 12: print('OVERFLOW', w, size, len(_t), _t[:70])
    if len(lines) * (size + 5) > h + 2: print('TOO TALL', h, len(lines), lines[0][:40])
    s = f'<rect x="{x}" y="{y}" width="{w}" height="{h}" rx="6" fill="{fill}" stroke="{LINE}" stroke-width="1.2"{" stroke-dasharray=\"6 4\"" if dash else ""}/>'
    n = len(lines); lh = size + 5
    y0 = y + h / 2 - (n - 1) * lh / 2 + size * 0.35
    tx = x + w / 2 if align == 'middle' else x + 10
    for i, t in enumerate(lines):
        fw = ' font-weight="600"' if (i == 0 and bold_first) else ''
        s += f'<text x="{tx}" y="{y0 + i * lh:.1f}" text-anchor="{"middle" if align == "middle" else "start"}" font-size="{size}" fill="{ink}"{fw}>{e(t)}</text>'
    return s

def label(x, y, t, size=14, fill=LAVD, anchor='start', bold=True):
    return f'<text x="{x}" y="{y}" text-anchor="{anchor}" font-size="{size}" fill="{fill}"{" font-weight=\"600\"" if bold else ""}>{e(t)}</text>'

MK = ['ar1']
def arrow(x1, y1, x2, y2, dash=False, both=False):
    m = MK[0]
    return (f'<line x1="{x1}" y1="{y1}" x2="{x2}" y2="{y2}" stroke="{LAVD}" stroke-width="1.6"'
            f'{" stroke-dasharray=\"6 4\"" if dash else ""} marker-end="url(#{m})"{(" marker-start=\"url(#" + m + ")\"") if both else ""}/>')

def svg(i, w, h, title, desc, body):
    return (f'<div class="scroll"><svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {w} {h}" width="{w}" style="width:100%;height:auto;display:block" '
            f'role="img" aria-labelledby="t{i} d{i}" font-family="\'Segoe UI\',\'Inter\',system-ui,sans-serif"><title id="t{i}">{e(title)}</title><desc id="d{i}">{e(desc)}</desc>'
            f'<defs><marker id="ar{i}" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse"><path d="M0 0L10 5L0 10z" fill="{LAVD}"/></marker></defs>'
            f'{body}</svg></div>')

# ---------- Diagram 1: system ----------
MK[0] = 'ar1'
b = ''
users = [('Staff browser', 'Angular SPA (frontend/)', 'work, assets, reports, admin'), ('Requester', 'public /r intake form', 'and status by code (no sign-in)'),
         ('Native mobile app', 'Expo 58 / React Native 0.88', 'offline queue; build-time address'),
         ('API clients', 'API key X-Api-Key', 'service accounts, OpenAPI v1'), ('BI tool', 'per-organization BI login', 'reads reporting.bi_* views'),
         ('Operator', 'operator console', 'platform registry only')]
for k, (a, c, d) in enumerate(users):
    b += box(40 + k * 238, 20, 222, 66, LAV, [a, c, d], 12)
b += arrow(750, 86, 750, 120)
b += box(40, 120, 1420, 50, GREY, ['Edge: Caddy 2 in the web image (deploy/Caddyfile). WW_TLS_MODE files | internal | edge (edge: plain HTTP 8080 behind Azure Front Door or AWS ALB; edge key on Azure only)',
                                   'static SPA, same-origin /api proxy to the API, security headers; database and file store are never reachable from outside'], 12)
b += arrow(440, 170, 440, 200)
b += box(40, 200, 820, 380, BLUE, [], 12)
b += label(56, 224, 'API host (Wrenchwell.Api): 29 module projects, each with a .Contracts project; 1350 documented operations', 13, BLUED)
mods = ['Tenancy', 'Identity', 'Access', 'Audit', 'Retention', 'Config', 'Rules', 'Locations', 'Assets', 'Meters', 'Labels', 'Files', 'Imports', 'Exports',
        'Work', 'Scheduling', 'Operations', 'Inventory', 'Purchasing', 'Refrigerant', 'Calculations', 'Catalog', 'Reporting', 'Notifications', 'Automation',
        'Mobile', 'Food', 'Healthcare', 'Platform']
for k, m in enumerate(mods):
    r, c = divmod(k, 6)
    b += box(56 + c * 132, 238 + r * 44, 124, 36, TINT, [m], 12, False)
b += box(56, 462, 788, 50, '#FFFFFF', ['Shared: SharedKernel, Data (EF Core runner, generated entities, setup), Hosting (jobs, registration),',
                                        'Packs.Contracts + Packs.Content (six pack folders, 10 JSON files; one loader keyed on content.version)'], 12, False)
b += box(56, 520, 788, 48, '#FFFFFF', ['Every request: sign-in or API key, permission check (area.verb), set_config(app.org_id) per transaction;',
                                        'operator routes run in the same host and are not in the OpenAPI document'], 12, False)
b += box(880, 200, 580, 170, GREEN, ['Worker host (Wrenchwell.Worker): no published port, /healthz on 5401 inside', 'one job loop (JobLoop): start-up upgrade and PM sweep, then a cycle',
                                      'of per-organization jobs, each step in its own transaction with app.org_id',
                                      'outbox and mail, push dispatch (fake provider only), PM and clocks,', 'retention and purges, reports and KPI snapshots, webhooks feed, sync purges',
                                      'catalogue: Technical Architecture v3 section 17'], 12)
b += box(880, 384, 580, 196, GREY, ['Tools (Wrenchwell.Tools, inside the api image; compose profile "tools")', '24 verbs, for example:',
                                     'bootstrap, bootstrap-managed, bootstrap-verify, migrate, load-packs,', 'audit-verify, partitions, tenant-export, tenant-import,',
                                     'files-archive, files-restore, backup-put, backup-get,', 'dp-keys-rotate, create-operator, break-glass-unlock'], 12)
b += arrow(450, 580, 450, 620) + arrow(1170, 580, 1170, 620)
b += box(40, 620, 900, 210, GREEN, [], 12)
b += label(56, 644, 'PostgreSQL 18.6: one database, 5 schemas, 342 tables (323 with FORCE row-level security), 209 migrations M001-M295', 13, GREEND)
sch = [('platform 23', 'registry, operator realm', AMB), ('app 303', 'tenant business data', BLUE), ('audit 5', 'chain, seals, manifest', RED),
       ('rules 10', 'rules, retention', TINT), ('reporting 1 + 9 views', 'BI read model', GREY)]
for k, (a, c, f) in enumerate(sch):
    b += box(56 + k * 176, 658, 166, 62, f, [a, c], 12)
b += box(56, 732, 868, 84, '#FFFFFF', ['Roles: ww_owner (owns all objects, migrations), ww_app (API and Worker), ww_operator (platform schema, plus read on two rules tables),',
                                        'ww_reporting (NOLOGIN group of the BI logins). None is SUPERUSER or BYPASSRLS.',
                                        '16 SECURITY DEFINER functions owned by ww_owner (token resolvers, purges, BI organization lookup)'], 12, False)
b += box(960, 620, 500, 100, GREEN, ['File store behind IFileStore (Storage:Provider)', 'Local (default) | AzureBlob | S3; one StorageKey rule (organization prefix),',
                                      'create-only writes, malware scan hook (fail-closed)'], 12)
b += box(960, 730, 500, 100, RED, ['Backups', 'product backup to a separate write-once container (backup-put / backup-get);',
                                    'managed PITR is the primary database backup in the cloud kits'], 12)
b += box(40, 846, 1420, 54, BLUE, ['Outside services, all opt-in: OIDC identity provider (SAML 2.0 makes no outbound call), the organization\'s own SMTP server, the licensee\'s Azure Blob or S3 account,',
                                    'webhook consumers PULL the feed (no outbound push); no real push sender ships (RF19-15); no other outbound call (docs/security/egress.md)'], 12)
d1 = svg(1, 1500, 920, 'Wrenchwell system as built', 'Users and clients at the top, the Caddy edge, the API host with 29 modules, the Worker and Tools, PostgreSQL with five schemas and four roles, the file store and backups, and the licensee services.', b)

# ---------- Diagram 2: deployment views ----------
MK[0] = 'ar2'
b = ''
cols = [('Compose on one server (deploy/compose.yaml)', [('web (Caddy)', '443 -> 8443, 80 -> 8080', GREY), ('api', 'internal :5400', BLUE), ('worker', 'no published port; /healthz on 5401 inside', GREEN),
                                                        ('tools', 'api image, run on demand', GREY), ('postgres 18.6', 'container, volume', GREEN),
                                                        ('files and key ring', 'volumes (key protection overlay)', GREEN)]),
        ('Azure kit (deploy/azure, Bicep)', [('Front Door', 'managed certificate, edge key', LAV), ('Container Apps', 'web (edge mode), api, worker; tools job', BLUE),
                                             ('PostgreSQL flexible server 18', '(18.6 per documentation read); or VM fallback', GREEN), ('Key Vault', 'secrets mounted as files', AMB),
                                             ('Storage account', 'Blob files + backups; Azure Files key ring', GREEN), ('Registry, monitoring, network', 'two identities: apps and tools job', GREY)]),
        ('AWS kit (deploy/aws, Terraform)', [('ALB + ACM', 'TLS ends here; web in edge mode', LAV), ('ECS Fargate', 'web, api, worker; tools task', BLUE),
                                            ('RDS PostgreSQL 18', '(18.6 per documentation read); or EC2 fallback', GREEN), ('Secrets Manager', 'written to 0400 files by an entrypoint', AMB),
                                            ('S3', 'files + write-once backups bucket', GREEN), ('EFS, ECR, logs, network', 'EFS holds the key ring', GREY)])]
for k, (t, items) in enumerate(cols):
    x = 40 + k * 480
    b += box(x, 20, 460, 44, TINT, [t], 13)
    for j, (a, c, f) in enumerate(items):
        b += box(x, 76 + j * 70, 460, 60, f, [a, c], 12)
b += box(40, 500, 1420, 70, AMB, ['Cloud kits: proven by dry run only (what-if / plan with FAKE inputs, bicep and terraform lint, shellcheck, PSScriptAnalyzer). Nothing was deployed: live-proof owed (docs/install/kit-verification.md).',
                                   'Managed PostgreSQL 18.6: documentation read on 2026-12-08, not verified by deployment (docs/install/managed-postgres-versions.md). Roles by bootstrap-managed (CREATEROLE and CREATEDB only), checked by bootstrap-verify.'], 12, False)
d2 = svg(2, 1500, 590, 'Deployment views', 'Three columns: compose on one server, the Azure kit and the AWS kit, each with edge, app containers, database, secrets, storage and support services; a note that the cloud kits are proven by dry run only.', b)

# ---------- Diagram 3: tenancy and records ----------
MK[0] = 'ar3'
b = ''
b += box(40, 20, 300, 90, LAV, ['Request', 'session, API key, badge or mobile token', 'resolves user and organization'], 12)
b += arrow(340, 65, 400, 65)
b += box(400, 20, 340, 90, BLUE, ['Unit of work (ww_app)', 'BEGIN; set_config(app.org_id, org, true)', 'no setting = no rows (fail closed)'], 12)
b += arrow(740, 65, 800, 65)
b += box(800, 20, 660, 90, GREEN, ['Row-level security, FORCE on 323 tables', 'tenant policy ww_tenant_isolation: org_id = NULLIF(current_setting(app.org_id), \'\')::uuid',
                                    'classes: tenant 284, BI read 10, owner 18, dual 4, operator 5, person 1, registry 1; no org_id 19'], 12)
b += box(40, 140, 450, 150, RED, ['Audit chain (audit schema)', 'audit_event partitioned by month, insert-only;', 'chain head per organization advanced by ww_app',
                                   '(no database guard: RF19-3); seals + audit-verify detect tampering;', 'export_manifest writable after completion (RF19-4)'], 12)
b += box(520, 140, 450, 150, AMB, ['Retention and holds (rules schema)', '286 record types; 61 seeded default policies;', 'delete guard on 41 tables (WW002) unless approved purge,',
                                    'eligible stamp, no open legal hold;', 'document revisions never deletable (RF19-28)'], 12)
b += box(1000, 140, 460, 150, BLUE, ['Signatures', 'app.signature (6 subject types) and app.record_signature', '(5 subjects); people only; two levels with methods per record type;',
                                      'signed_at within 120 s of the database clock;', 'signing locks and step-up'], 12)
b += box(40, 320, 700, 96, GREY, ['Export', 'tenant export of every org_id table in platform, app, audit, rules; secret columns redacted,',
                                   'credential and per-person preference tables left out;', 'protected .wwenc download (offline procedure owed: RF19-2)'], 12)
b += box(760, 320, 700, 90, GREY, ['Never deleted, insert-only, append-only', 'tg_reject_delete 206 tables, tg_reject_update_delete 21, tg_reject_update 43,',
                                    'tg_immutable_keys 272 (no change of id or org_id); lifecycle instead of soft delete'], 12)
d3 = svg(3, 1500, 430, 'Tenancy and records', 'How a request gets its organization, how row-level security isolates it, and the audit, retention, signature, export and immutability controls that keep records.', b)

# ---------- Diagram 4: pack content ----------
MK[0] = 'ar4'
b = ''
packs = ['safety', 'fleet', 'healthcare', 'food', 'hvac_refrigerant', 'regulated_records']
b += label(40, 30, 'Pack content (backend/src/Wrenchwell.Packs.Content): six folders, 10 JSON files', 14)
for k, p in enumerate(packs):
    b += box(40, 44 + k * 52, 260, 42, LAV, [p], 12, False)
b += arrow(300, 190, 380, 190)
b += box(380, 120, 300, 140, GREY, ['Loader (Tools verbs)', 'load-packs: manifest check;', 'import-pack: also the detached', 'ECDSA signature;', 'version = content.version'], 12)
b += arrow(680, 190, 760, 190)
b += box(760, 30, 330, 320, BLUE, ['Core engines (all built)', 'record types and layouts', 'rule sets (as-of values)', 'retention policies (pack defaults)', 'checklists and inspections',
                                    'permits and clocks', 'signatures and certifications', 'calculations', 'KPIs and reports'], 12)
b += arrow(1090, 190, 1170, 190)
b += box(1170, 60, 290, 260, GREEN, ['Records kept', 'app.pack_record (+ entries, addenda)', 'work orders, permits, inspections', 'calibration, refrigerant, food,', 'healthcare records',
                                      'under retention, audit and signatures'], 12)
b += box(40, 362, 1420, 56, AMB, ['A pack adds data, never code: switching a pack on registers its record types, rules and defaults for the organization;', 'switch-off is refused per site while items under the pack are open, for example permits, clocks, signatures, signing locks, holds, records, review tasks.'], 12, False)
d4 = svg(4, 1500, 430, 'Pack content flow', 'Six signed JSON packs on the left go through one loader into the core engines, which keep records under retention, audit and signatures.', b)

# ---------- Diagram 5: mobile sync ----------
MK[0] = 'ar5'
b = ''
b += box(40, 20, 380, 360, LAV, ['Native app (mobile/)', 'SQLCipher store, offline queue (mobile/src/queue)', 'server address fixed at build time', 'device registered with a device secret',
                                  'bearer + refresh tokens (rotation, reuse detection)', 'badge + PIN sign-in on shared devices', 'scan: QR and barcodes', 'remote wipe on request'], 12)
steps = [('POST /mobile/devices', 'register; status, mode, wipe'), ('GET /mobile/sync/manifest, /changes, /catalogue; POST /fetch', 'download what the device may hold (cursor per collection)'),
         ('POST /mobile/sync/runs', 'upload queued operations (idempotent by client id)'), ('POST /mobile/sync/reconcile', 'confirm what applied'),
         ('POST /mobile/sync/conflicts; GET /sync-conflicts', 'office resolves conflicts on technician-owned fields'),
         ('POST /mobile/sync/quarantine', 'held when the user or device was revoked offline')]
for k, (a, c) in enumerate(steps):
    b += arrow(420, 50 + k * 56, 520, 50 + k * 56, both=True)
    b += box(520, 26 + k * 56, 520, 48, BLUE, [a, c], 12)
b += box(1070, 20, 390, 170, AMB, ['Quarantine (administrators)', 'GET /devices/quarantine; accept or reject', 'with a reason (logged); per-device counter', 'app.sync_quarantine_rate (M295, per minute,',
                                    'database clock); ageing notice not built (RF19-17)'], 12)
b += box(1070, 210, 390, 170, GREEN, ['Server side', 'Modules.Mobile;', 'Worker purges expired tokens, runs and', 'push registrations (SECURITY DEFINER);',
                                       'push sends through the fake provider only'], 12)
d5 = svg(5, 1500, 400, 'Mobile sync flow', 'The native app on the left exchanges registration, download, upload, reconcile, conflict and quarantine calls with the API; administrators decide quarantined items.', b)

agree = [('System (1)', '2 tiers, 4 layout, 5 module and API map, 17 Worker jobs', 'module names = backend/src/Wrenchwell.Modules.* (29); counts V14-V17'),
         ('System (1), Deployment (2)', '18 packaging and deployment, 20 scaling', 'compose services, Caddy modes, kit files under deploy/azure and deploy/aws'),
         ('Tenancy and records (3)', '6 data layer, 9 audit, 10 retention, 8 signatures, 13 exports', 'counts from Wrenchwell_PDM_v3.html (V36-V48)'),
         ('Pack content (4)', '11 rules, clocks, calculations, pack loader', 'packs = folders of Wrenchwell.Packs.Content'),
         ('Mobile sync (5)', '15 mobile and offline sync', 'routes = /api/v1/mobile and /devices in docs/api/openapi.v1.json')]
rows = ''.join(f'<tr><td>{e(a)}</td><td>{e(c)}</td><td>{e(d)}</td></tr>' for a, c, d in agree)

page = f'''<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8"><title>Wrenchwell - Architecture Diagram v3</title>
<meta name="viewport" content="width=device-width, initial-scale=1">{css}</head><body>
<header><h1>Wrenchwell - Architecture Diagram v3</h1><p>Run 19 | 2026-12-10 | Illustrates <a href="Wrenchwell_Technical_Architecture_v3.html">Wrenchwell_Technical_Architecture_v3.html</a>, which governs; where they disagree this diagram is wrong. v1 and v2 stay unchanged next to this file.</p></header>
<main>
<p class="note"><b>Verified against:</b> main 6507b61f (code, 2026-12-10); drawn by hand from code reads (backend/src project folders, deploy/compose.yaml, deploy/Caddyfile, deploy/azure, deploy/aws, Wrenchwell.Tools verbs, docs/api/openapi.v1.json mobile routes, mobile/package.json, mobile/app.json) and the counts in <a href="run19-verification.md">run19-verification.md</a> (V-rows) and <a href="Wrenchwell_PDM_v3.html">Wrenchwell_PDM_v3.html</a>. Everything drawn is built; nothing planned is drawn. The drift record (<a href="run19-drift-record.md">run19-drift-record.md</a>) lists what v2 drew differently.</p>
<h2>What changed from v2 (read this first)</h2>
<ul>
<li>Nothing is "planned" any more: Module K, the six packs, the native mobile app with offline sync, SAML and passkeys are built (v2 drew them dashed).</li>
<li>29 module projects (v2: 18), 342 tables (v2: 121), migrations to M295 (v2: M024).</li>
<li>Four database roles (v2: three): ww_reporting and the per-organization BI logins; 16 SECURITY DEFINER functions (v2: none). There is no org_directory view.</li>
<li>Tools is a set of 24 verbs inside the api image, not a separate image.</li>
<li>File store providers Local, AzureBlob and S3; write-once product backups; Caddy edge mode; the Azure and AWS kits (dry run only).</li>
<li>Webhooks are a pull feed; push has only a fake sender; opt-in SMTP and cloud storage are the only outbound calls besides an OIDC provider.</li>
</ul>
<h2>Diagram 1: system as built</h2>
{d1}
<h2>Diagram 2: deployment views</h2>
{d2}
<h2>Diagram 3: tenancy and records</h2>
{d3}
<h2>Diagram 4: a pack adds data, the core does the work (built)</h2>
{d4}
<h2>Diagram 5: mobile and offline sync</h2>
{d5}
<h2>Legend</h2>
<ul class="leg">
<li><span class="sw" style="background:{LAV}"></span>Users, clients, edge entry, pack content</li>
<li><span class="sw" style="background:{BLUE}"></span>API host, request flow, licensee services</li>
<li><span class="sw" style="background:{GREEN}"></span>Worker, database, file store, records kept</li>
<li><span class="sw" style="background:{AMB}"></span>Platform data, secrets, warnings (owed proof)</li>
<li><span class="sw" style="background:{RED}"></span>Audit and backups (write-once)</li>
<li><span class="sw" style="background:{GREY}"></span>Proxy, tooling, controls</li>
<li>Arrow: runtime flow (the Worker publishes no port: it serves only /healthz on 5401 inside the network, and reaches the database and the file store)</li><li>Trigger counts are counted by trigger function over distinct tables, excluding partitions.</li>
</ul>
<h2>How this agrees with the Technical Architecture v3</h2>
<table><thead><tr><th>Diagram</th><th>Technical Architecture v3 chapters</th><th>Source of the drawn facts</th></tr></thead><tbody>{rows}</tbody></table>
<h2>Assumptions and open items</h2>
<ul>
<li>The cloud deployment views show what the kits define; none was deployed (live-proof owed).</li>
<li>Findings drawn on the diagrams (RF19-2, RF19-3, RF19-4, RF19-15, RF19-17, RF19-28) are recorded, not fixed; see the drift record.</li>
<li>Port numbers are the container defaults in deploy/compose.yaml; dev ports differ per run.</li>
</ul>
</main></body></html>
'''
open(OUT, 'w', encoding='utf-8', newline='\n').write(page)
print(len(page))
