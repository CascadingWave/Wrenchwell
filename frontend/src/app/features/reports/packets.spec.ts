import { Opened, buttons, choose, errorAt, field, fill, flushProblem, form, links, open, opIdOf, path, pending, request, seen, step, text, visible } from './reports-spec-kit';
import {
  EXPORTS_URL, EXPORT_URL, FORM_KEYS_R4, PACKET_ALL_SITES, PACKET_CANCEL_URL, PACKET_FILE_URL, PACKET_UNSUPPORTED, READY, WORK_ORDERS, WORK_ORDERS_URL, packet,
} from './reports-spec-kit-r4';

/**
 * Run 6 R4b (QA, red first) scr-rpt-packet "Audit packets" at /reports/packets (lazy child of the ONE 'reports' parent; mockup
 * scr-rpt-packet.html; RPT-17-AC1/AC4/AC6/AC7). API (built, RecordsEndpoints.cs E-25..E-28): POST /exports { kind: "record_packet",
 * entityType: "work_order", entityId, formats: ["readable", "electronic"] } -> 202 { id, status: "queued" }; 403 packet_needs_all_sites
 * (records.export on ALL sites), 403 without reports.export, 404 an invisible record, 422 packet_record_unsupported (asset and PM schedule:
 * PARTIAL, K327), 422 formats_invalid; GET /exports/{id} -> RecordPacketView { state queued | assembling | ready | failed | cancelled |
 * expired, bytes, sha256, error }; GET /exports/{id}/file -> application/zip to the requester only (409 packet_not_ready, 410 packet_expired);
 * POST /exports/{id}/cancel while queued (409 packet_not_cancellable).
 * Built gaps (flagged): no list route of a person's packets (the page shows the packets requested in this visit); entityId is a uuid, so the
 * page resolves the typed record number through GET /work-orders.
 * Binding UI decisions: form data-ww-form "rpt-packet-form"; one ZIP (HTML readable view, CSV and JSON, the attachment files); no PDF.
 * QA assumptions (flagged): labels "Record type" (select: Work order, Asset, PM schedule), "Record number" (text), optional "Formats"
 * checkboxes (both ticked by default); buttons "Create packet", "Download packet (ZIP)" (a link to the file route), "Cancel request"; the
 * first status read follows the accepted request at once (later reads may poll).
 */

afterEach(() => { seen.length = 0; });

const URL = '/reports/packets';
const table = (o: Record<string, unknown> = {}) => ({ [WORK_ORDERS_URL]: WORK_ORDERS, ...o });

async function request1(o: Opened, number = 'WO-2026-000445', type = /Work order/): Promise<void> {
  const f = form(FORM_KEYS_R4.packet)!;
  choose(f, /^Record type/, 'work_order', type);
  fill(f, /^Record number/, number);
  await step(o);
  buttons(form(FORM_KEYS_R4.packet)!, /^Create packet$/)[0].click();
  await step(o);
}

describe('scr-rpt-packet (RPT-17)', () => {
  it('R6R4_PKT_GivenThePage_WhenOpened_ThenH1TheFormKeyAndWhatAPacketContainsWithoutPdf', async () => {
    const o = await open(URL, table());
    expect(text(o.el.querySelector('h1'))).toBe('Audit packets');
    expect(form(FORM_KEYS_R4.packet), 'form rpt-packet-form').toBeTruthy();
    const page = text(o.el);
    expect(page).toMatch(/HTML/);
    expect(page).toMatch(/CSV/);
    expect(page).toMatch(/JSON/);
    expect(page).toMatch(/attachment/i);
    expect(page).toMatch(/ZIP/);
    expect(page, 'no single-file document').not.toMatch(/\bPDF\b/);
  });

  it('RPT17_AC1_GivenAWorkOrderNumber_WhenCreated_ThenPostExportsRecordPacketWithTheResolvedIdAndOperationId', async () => {
    const o = await open(URL, table());
    await request1(o);
    expect(seen.some((r) => path(r.request) === WORK_ORDERS_URL), 'the typed number is resolved through GET /work-orders').toBe(true);
    const r = await request(o, EXPORTS_URL, 'POST');
    expect(opIdOf(r)).toBeTruthy();
    const b = r.request.body as { kind: string; entityType: string; entityId: string; formats: string[] };
    expect([b.kind, b.entityType, b.entityId]).toEqual(['record_packet', 'work_order', 'wo-1']);
    expect([...b.formats].sort()).toEqual(['electronic', 'readable']);
    r.flush({ id: 'pk-1', status: 'queued' }, { status: 202, statusText: 'Accepted' });
    await step(o, { [EXPORT_URL('pk-1')]: packet() });
    expect(visible(o.el)).toMatch(/Queued|being prepared|Waiting/i);
    expect(visible(o.el)).toContain('WO-2026-000445');
  });

  it('RPT17_AC6_GivenTheJobFinished_WhenRead_ThenReadyWithSizeAndADownloadOfTheZipRoute', async () => {
    const o = await open(URL, table());
    await request1(o);
    (await request(o, EXPORTS_URL, 'POST')).flush({ id: 'pk-1', status: 'queued' }, { status: 202, statusText: 'Accepted' });
    await step(o, { [EXPORT_URL('pk-1')]: READY() });
    await step(o, { [EXPORT_URL('pk-1')]: READY() });
    expect(visible(o.el)).toMatch(/Ready/);
    expect(visible(o.el)).toMatch(/2\.4 MB|2,4 MB|2\.5 MB/);
    const dl = links(o.el, new RegExp(`${PACKET_FILE_URL('pk-1').replace(/\//g, '\\/')}$`));
    expect(dl.length, 'Download packet (ZIP) -> GET /exports/{id}/file').toBeGreaterThan(0);
    expect(text(dl[0])).toMatch(/Download packet/);
  });

  it('RPT17_AC4_GivenExportOnNamedSitesOnly_WhenCreated_ThenTheServerMessageAndNoPacketListed', async () => {
    const o = await open(URL, table());
    await request1(o);
    flushProblem(await request(o, EXPORTS_URL, 'POST'), 403, 'packet_needs_all_sites', {}, PACKET_ALL_SITES);
    await step(o);
    expect(visible(o.el)).toContain(PACKET_ALL_SITES);
    expect(links(o.el, /\/exports\/[^/]+\/file$/)).toEqual([]);
  });

  it('RPT17_AC3_GivenAnAssetPacket_WhenTheServerRefusesTheKind_ThenItsMessageShows', async () => {
    const o = await open(URL, { ...table(), '/api/v1/assets': { items: [{ id: 'as-1', assetNumber: 'CNV-04', name: 'Conveyor 4' }], total: 1, pageNumber: 1, pageSize: 25 } });
    const f = form(FORM_KEYS_R4.packet)!;
    choose(f, /^Record type/, 'asset', /Asset/);
    fill(f, /^Record number/, 'CNV-04');
    await step(o);
    buttons(form(FORM_KEYS_R4.packet)!, /^Create packet$/)[0].click();
    await step(o);
    const posted = pending(o, EXPORTS_URL);
    if (posted.length) {
      flushProblem(posted[0], 422, 'packet_record_unsupported', {}, PACKET_UNSUPPORTED);
      await step(o);
      expect(visible(o.el)).toContain(PACKET_UNSUPPORTED);
    } else {
      expect(visible(o.el), 'refused before sending, with the same reason').toMatch(/work orders/i);
    }
  });

  it('RPT17_GivenAnUnknownNumber_WhenCreated_ThenNotFoundAtTheFieldAndNoPost', async () => {
    const o = await open(URL, { [WORK_ORDERS_URL]: { items: [], total: 0, pageNumber: 1, pageSize: 25 } });
    await request1(o, 'WO-2026-009999');
    expect(errorAt(field(form(FORM_KEYS_R4.packet)!, /^Record number/)) || visible(o.el)).toMatch(/WO-2026-009999|not found|No work order/i);
    expect(pending(o, EXPORTS_URL)).toEqual([]);
  });

  it('RPT17_GivenNoRecordNumber_WhenCreated_ThenAFieldErrorAndNoPost', async () => {
    const o = await open(URL, table());
    buttons(form(FORM_KEYS_R4.packet)!, /^Create packet$/)[0].click();
    await step(o);
    expect(errorAt(field(form(FORM_KEYS_R4.packet)!, /^Record number/))).not.toBe('');
    expect(pending(o, EXPORTS_URL)).toEqual([]);
  });

  it('RPT17_GivenAQueuedPacket_WhenCancelled_ThenPostCancel', async () => {
    const o = await open(URL, table());
    await request1(o);
    (await request(o, EXPORTS_URL, 'POST')).flush({ id: 'pk-1', status: 'queued' }, { status: 202, statusText: 'Accepted' });
    await step(o, { [EXPORT_URL('pk-1')]: packet() });
    buttons(o.el, /^Cancel( request| packet)?$/).filter((b) => !b.closest(`form[data-ww-form="${FORM_KEYS_R4.packet}"]`))[0].click();
    await step(o);
    const r = await request(o, PACKET_CANCEL_URL('pk-1'), 'POST');
    r.flush(packet({ state: 'cancelled' }));
    await step(o, { [EXPORT_URL('pk-1')]: packet({ state: 'cancelled' }) });
    expect(visible(o.el)).toMatch(/Cancelled/i);
  });

  it('RPT17_SHORTCUT_GivenTheRecordQueryFromADetailScreen_WhenCreated_ThenTheRecordIsPrefilledAndPosted', async () => {
    const o = await open(`${URL}?record=work_order:wo-1`, { ...table(), [`${WORK_ORDERS_URL}/wo-1`]: { ...WORK_ORDERS.items[0] } });
    const f = form(FORM_KEYS_R4.packet)!;
    expect((field(f, /^Record type/) as HTMLSelectElement).value, 'prefilled type').toMatch(/work_order/);
    expect(text(o.el), 'the record is named').toContain('WO-2026-000445');
    buttons(f, /^Create packet$/)[0].click();
    await step(o);
    const b = (await request(o, EXPORTS_URL, 'POST')).request.body as { entityType: string; entityId: string };
    expect([b.entityType, b.entityId]).toEqual(['work_order', 'wo-1']);
  });
});
