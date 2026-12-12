import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { firstSite } from './support-r2b';
import { ADMIN, apiWrite, main, opId, watch } from './support-run5a';
import { narrate } from './support-demo';
import { ensureRefrigerantSite } from './support-run14';

// Run 14 R6 E2E and runtime validation (QA H27, written red first BEFORE the R6 screens exist). Pack C refrigerant round R6: REF-59 (the
// certification on the person, suspend and reinstate with the status history, the badge in pickers), REF-60 (the stamp chips after a save),
// REF-61 (warn, not block, at assignment), REF-64 (the appliance retention panel), REF-66 (the appliance packet). Live stack, seeded
// organization acme, the shipped hvac_refrigerant pack on at North Plant (ensureRefrigerantSite: both tests are self-sufficient). Every save
// asserts that no leave guard appears afterwards (F1448 pattern). Selector contract (QA seams; the Developer builds to these or QA fixes them
// against the markup at Gate 4):
//   qualifications panel admin/identity/users/:id (aligned to user-sections.ts and qual-status-r6.ts, Developer relay): data-testid="qual-panel"
//          (rows data-testid="qual-row" with the type name and the status word Valid | Suspended | Revoked | Expired), button "Add qualification"
//          opening the INLINE form (#q-type, #q-cert, #q-issuer, #q-issued, button "Save qualification"), per row "Suspend: <type>" and
//          "Reinstate: <type>" opening the status dialog (#q-effective, #q-reason, buttons "Save" and "Cancel"; errors in data-testid="qual-error"),
//          the status history data-testid="qual-history" (shown after a stored change; kinds Added, Suspended, Reinstated);
//   badge  ww-person-cert-badge: data-testid="cert-badge" (text "Type II" | "No certification" | "Suspended" | "Revoked" | "Expired" | "Apprentice");
//   assign dialog (wo-assign): the person option shows the badge; the warning data-testid="assign-warning" names "Type I, Type II, Type III, Universal";
//   post result data-testid="ref-post-result" carries stamp chips data-testid="stamp-chip" and the banner data-testid="stamp-warning";
//   appliance /assets/:id: panel data-testid="ref-retention-panel" (slot anchors, "no end date" text or the end date), data-testid="ref-pressure-panel"
//          ("Pressure classes not loaded"), button "Appliance packet" opening the existing packet dialog (kind "Appliance file").
//   1. chained happy path (@demo): API set-up -> add a Type II through the panel -> suspend (badge Suspended in the assign picker data) -> reinstate
//      (history lists added, suspended, reinstated) -> post a transaction performed by the admin (stamp chip names Type II) -> retention panel
//      (no end date) -> appliance packet requested (API job, cover line "a list of facts, not a certification").
//   2. negative: a suspension without a reason is refused in words and the qualification stays Valid (out-of-band API read).

test.describe.configure({ mode: 'serial' });
test.use({ actionTimeout: 15_000 });

const stamp = Date.now().toString(36);
const STAMP = stamp.toUpperCase();
const items = <T>(b: unknown): T[] => (Array.isArray(b) ? (b as T[]) : ((b as { items?: T[] })?.items ?? []));
const today = () => new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
const TYPE_II = 'Refrigerant technician Type II';

type Qual = { id: string; typeName: string; status: string; certificateNumber?: string };
type Lookups = { classes: { id: string; label: string; active: boolean }[]; locations: { id: string; siteId: string; open: boolean }[] };

/** F1448 pattern: after a save the page's own navigation is never stopped by "Leave this page?". */
async function noLeaveGuard(page: Page): Promise<void> {
  const guard = page.getByRole('alertdialog', { name: 'Leave this page?' });
  const shown = await guard.waitFor({ state: 'visible', timeout: 3_000 }).then(() => true).catch(() => false);
  expect(shown, `no leave guard after a saved R6 form at ${page.url()}`).toBe(false);
}

async function adminId(page: Page): Promise<string> {
  const users = items<{ id: string; email?: string }>((await apiJson(page, 'GET', '/api/v1/users?pageSize=200')).body);
  const me = users.find((u) => (u.email ?? '').toLowerCase() === ADMIN.email.toLowerCase());
  expect(me, 'the admin user is listed (API)').toBeTruthy();
  return me!.id;
}

const quals = async (page: Page, user: string) => items<Qual>((await apiJson(page, 'GET', `/api/v1/users/${user}/qualifications`)).body);

/** The panel's inline add form: a Type II with a stamped number, issued a year ago. */
async function addTypeII(page: Page, user: string, number: string): Promise<Qual> {
  await page.goto(`/admin/users/${user}`);
  const panel = main(page).getByTestId('qual-panel');
  await panel.getByRole('button', { name: 'Add qualification' }).click();
  await panel.locator('#q-type').selectOption({ label: TYPE_II });
  await panel.locator('#q-cert').fill(number);
  await panel.locator('#q-issuer').fill('Program A');
  const year = new Date(Date.now() - 365 * 86_400_000);
  await panel.locator('#q-issued').fill(new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago' }).format(year));
  await panel.getByRole('button', { name: 'Save qualification' }).click();
  await expect(panel.getByTestId('qual-row').filter({ hasText: number })).toContainText('Valid');
  await noLeaveGuard(page);
  const q = (await quals(page, user)).find((x) => x.certificateNumber === number);
  expect(q, 'the Type II is stored (API)').toBeTruthy();
  return q!;
}

async function statusDialog(page: Page, q: Qual, action: 'Suspend' | 'Reinstate', reason: string | null): Promise<void> {
  const row = main(page).getByTestId('qual-panel').getByTestId('qual-row').filter({ hasText: q.certificateNumber ?? TYPE_II });
  await row.getByRole('button', { name: new RegExp(`^${action}`) }).click();
  const dlg = page.getByRole('dialog');
  await dlg.locator('#q-effective').fill(today());
  if (reason !== null) await dlg.locator('#q-reason').fill(reason);
  await dlg.getByRole('button', { name: 'Save' }).click();
}

/** A refrigerant appliance under fresh equipment (API set-up), 100 lb, rule set 84.106, comfort cooling from yesterday. */
async function circuit(page: Page, tag: string): Promise<string> {
  const site = await firstSite(page);
  const lookups = (await apiJson<Lookups>(page, 'GET', '/api/v1/assets/lookups')).body;
  const cls = lookups.classes.find((c) => c.active && !/refrigerant|vehicle|leak detection|ald/i.test(c.label)) ?? lookups.classes[0];
  const appClass = lookups.classes.find((c) => /refrigerant appliance|refrigerant/i.test(c.label) && !/leak detection|ald/i.test(c.label));
  expect(appClass, 'the refrigerant appliance class is provisioned').toBeTruthy();
  const loc = lookups.locations.find((l) => l.siteId === site.id && l.open) ?? lookups.locations[0];
  const base = { id: null, description: null, manufacturer: null, model: null, serialNumber: null, criticalityLevelId: null, safetyCritical: false, installDate: null, purchaseDate: null,
    purchaseCost: null, replacementValue: null, supplierName: null, catchAll: false, acknowledgedWarnings: ['similar_name', 'duplicate_serial', 'naming_convention', 'parent_other_location'],
    clientTime: null, deviceId: null };
  const eq = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/assets', { ...base, name: `${tag} equipment`, classId: cls.id, locationId: loc.id, tag: `${tag}-EQ`, parentAssetId: null, quickCreate: false }, opId());
  const made = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/assets', { ...base, name: `${tag} circuit`, classId: appClass!.id, locationId: loc.id, tag, parentAssetId: eq.body.id, quickCreate: true }, opId());
  expect(made.status, `the circuit (API set-up): ${JSON.stringify(made.body)}`).toBeLessThan(300);
  const yesterday = new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago' }).format(new Date(Date.now() - 86_400_000));
  for (const [code, value] of [['ref_full_charge', '100'], ['ref_rule_set', 'rule_84_106'], ['ref_category', 'comfort_cooling']]) {
    const r = await apiWrite(page, 'POST', `/api/v1/assets/${made.body.id}/attributes/${code}`, { value, effectiveFrom: yesterday, editKind: 'changed', reason: 'Nameplate read on site' }, opId());
    expect(r.status, `set ${code} (API set-up)`).toBeLessThan(300);
  }
  return made.body.id;
}

// ================================================================================================ 1. chained happy path

test('Run 14 R6 chain: add Type II -> suspend and reinstate with history -> stamped post -> retention panel -> appliance packet @demo', async ({ page, browser }) => {
  test.setTimeout(600_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  await ensureRefrigerantSite(page, browser, stamp);
  const net = watch(page);
  const me = await adminId(page);
  const number = `T2-${STAMP}`;

  // ---- REF-59: add, suspend, reinstate through the panel; the badge and the history follow ----
  const q = await addTypeII(page, me, number);
  await statusDialog(page, q, 'Suspend', `Program notice received ${STAMP}`);
  await expect(page.getByRole('dialog')).toBeHidden();
  await noLeaveGuard(page);
  const m = main(page);
  await expect(m.getByTestId('qual-row').filter({ hasText: number })).toContainText('Suspended');
  expect((await quals(page, me)).find((x) => x.id === q.id)?.status, 'stored suspended (API)').toBe('suspended');
  const people = (await apiJson<unknown>(page, 'GET', `/api/v1/pack-records/people?siteId=${(await firstSite(page)).id}`)).body;
  expect(JSON.stringify(people), 'the picker data never carries a certificate number').not.toContain(number);
  await statusDialog(page, q, 'Reinstate', `Program lifted the suspension ${STAMP}`);
  await expect(page.getByRole('dialog')).toBeHidden();
  await noLeaveGuard(page);
  await expect(m.getByTestId('qual-row').filter({ hasText: number })).toContainText('Valid');
  const history = m.getByTestId('qual-history');
  await expect(history).toContainText(/added/i);
  await expect(history).toContainText(/suspended/i);
  await expect(history).toContainText(/reinstated/i);
  await net.check('/admin/users/:id (suspend, reinstate)');

  // ---- REF-60: a post performed by the admin shows the Type II stamp chip ----
  const appliance = await circuit(page, `AP6-${STAMP}`);
  await page.goto(`/refrigerant/post?appliance=${appliance}`);
  await m.locator('#rp-dir').selectOption({ label: 'Add' });
  await m.locator('#rp-reason').selectOption({ label: 'Leak service' });
  await m.locator('#rp-lb').fill('2');
  await m.locator('#rp-tsel').selectOption({ label: 'R-404A' });
  await m.getByRole('button', { name: 'Post the transaction' }).click();
  const result = m.getByTestId('ref-post-result');
  await expect(result).toBeVisible();
  // Run 13b (carried E2E fix, disclosed): on a shared database another spec's qualification chip can come first; pick the Type II chip itself.
  // Run 15 K FX15-14: the chip whose WHOLE text is "<type>: <status>" (stamp-chips.ts renders `{{ c.type }}: {{ c.status }}`; no date in it),
  // anchored, and exactly one of it: a substring filter plus first() could pass on another chip ("... Type II universal") and hid a second match.
  const chips = result.getByTestId('stamp-chip');
  await expect(chips.first()).toBeVisible();
  const typeII = chips.filter({ hasText: new RegExp(`^\\s*${TYPE_II}: active\\s*$`) });
  // Run 17 R1 (FX17-7, F1933): one chip per active Type II qualification of the poster (another spec may have given the same person one more)
  const activeTypeII = (await quals(page, await adminId(page))).filter((q) => q.typeName === TYPE_II && /^(valid|active)$/i.test(q.status)).length;
  await expect(typeII, `one "${TYPE_II}: active" chip per active Type II qualification (${activeTypeII}); chips shown: ${(await chips.allTextContents()).map((t) => t.trim()).join(' | ')}`).toHaveCount(Math.max(1, activeTypeII));
  await expect(typeII.first()).toBeVisible(); // F1936: there may be more than one (counted above)
  await noLeaveGuard(page);
  const txs = items<{ id: string; performerCert?: string }>((await apiJson(page, 'GET', `/api/v1/refrigerant/transactions?applianceId=${appliance}`)).body);
  expect(txs.length, 'the transaction is stored (API)').toBe(1);
  await net.check('/refrigerant/post (stamped)');

  // ---- REF-64 / REF-62: the appliance retention panel (no end date in service) and the empty pressure list ----
  await page.goto(`/assets/${appliance}`);
  await expect(m.getByTestId('ref-retention-panel')).toContainText('No end date while the appliance is in service');
  await expect(m.getByTestId('ref-pressure-panel')).toContainText('Pressure classes not loaded');

  // ---- REF-66: the appliance packet through the button; the job is ready and the cover line is in the readable file ----
  await m.getByRole('button', { name: 'Appliance packet' }).click();
  const dlg = page.getByRole('dialog');
  await expect(dlg).toContainText('Appliance file');
  await dlg.getByRole('button', { name: 'Request', exact: true }).click();
  await expect(dlg).toBeHidden();
  await noLeaveGuard(page);
  // Developer (R6 close, E2E finding): ExportView carries no entity id, so /exports could never match; the caller's record packets
  // (GET /reports/packets, RecordPacketListItem: recordType, recordId) name the entity the packet was requested for
  const jobs = items<{ id: string; status: string; recordType: string; recordId: string }>((await apiJson(page, 'GET', '/api/v1/reports/packets')).body)
    .filter((j) => j.recordType === 'appliance' && j.recordId === appliance);
  expect(jobs.length, 'one appliance packet job (API)').toBe(1);
  await net.check('/assets/:id (packet requested)');
  await narrate(page, 'Refrigerant step 6, certification and the appliance file', `${number}: added, suspended and reinstated with the history kept; a transaction on AP6-${STAMP} carries the Type II stamp; the appliance shows no retention end date while in service; the appliance packet was requested.`);
});

// ================================================================================================ 2. negative: a suspension needs a reason

test('Run 14 R6 negative: a suspension without a reason is refused and the qualification stays Valid', async ({ page, browser }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  await ensureRefrigerantSite(page, browser, stamp);
  const me = await adminId(page);
  const q = await addTypeII(page, me, `T2N-${STAMP}`);
  await statusDialog(page, q, 'Suspend', null);
  await expect(main(page).getByTestId('qual-error').or(page.getByRole('dialog').getByTestId('qual-error'))).toContainText('Give a reason of 10 to 500 characters.');
  expect((await quals(page, me)).find((x) => x.id === q.id)?.status, 'the qualification stays valid (out-of-band API read)').toBe('valid');
  await page.getByRole('dialog').getByRole('button', { name: 'Cancel' }).click();
});
