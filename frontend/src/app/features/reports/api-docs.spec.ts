import { ACCESS_SUPERVISOR, SUPERVISOR_PERMS, links, open, seen, text } from './reports-spec-kit';
import { OPENAPI_URL } from './reports-spec-kit-r4';

/**
 * Run 6 R4b (QA, red first) scr-api-docs "API" at /reports/api (lazy child of the ONE 'reports' parent; mockup scr-api-docs.html; PLT-29-AC1,
 * AC2, AC5, RPT-24-AC2). API (built, ApiSurfaceEndpoints.cs): GET /openapi.json (a signed-in person or a key) -> the OpenAPI 3 document;
 * the report and KPI reads GET /reports/{code}/rows, /reports/{code}/export.csv (reports.export), /kpis, /kpis/{code}/values,
 * /kpis/{code}/definition, and the pull feed GET /events?after= (PlatformR4Endpoints.cs). Every /api/v1 answer carries X-Api-Version: v1;
 * deprecated routes carry Deprecation and Sunset headers (docs/api/versioning.md: additive within v1, v2 a new prefix).
 * Binding UI decisions: the versioning policy text, the OpenAPI link, "keys never see costs"; a link to the webhooks page.
 * QA assumptions (flagged): the OpenAPI link is an anchor to /api/v1/openapi.json ("Download OpenAPI document (JSON)"); the page is static
 * text (no list request is required; the Developer may read the document for the operations table); X-Api-Key named as the header.
 */

afterEach(() => { seen.length = 0; });

const URL = '/reports/api';

describe('scr-api-docs (PLT-29, RPT-24)', () => {
  it('PLT29_AC1_GivenThePage_WhenOpened_ThenH1ApiAndTheVersionPolicyText', async () => {
    const o = await open(URL, {});
    expect(text(o.el.querySelector('h1'))).toBe('API');
    const page = text(o.el);
    expect(page).toContain('/api/v1');
    expect(page, 'additive within v1').toMatch(/only gains fields|additive/i);
    expect(page).toMatch(/Deprecation/);
    expect(page).toMatch(/Sunset/);
    expect(page, 'v2 is a new prefix').toContain('/api/v2');
  });

  it('PLT29_AC3_GivenThePage_WhenOpened_ThenTheOpenApiDocumentIsLinked', async () => {
    const o = await open(URL, {});
    const a = links(o.el, /^\/api\/v1\/openapi\.json$/);
    expect(a.length, 'Download OpenAPI document (JSON)').toBeGreaterThan(0);
    expect(text(a[0])).toMatch(/OpenAPI/);
    expect(OPENAPI_URL).toBe('/api/v1/openapi.json');
  });

  it('PLT29_AC5_RPT24_AC2_GivenThePage_WhenOpened_ThenKeysNeverSeeCostsAndTheHeaderIsXApiKey', async () => {
    const o = await open(URL, {});
    const page = text(o.el);
    expect(page).toMatch(/Keys never see cost/i);
    expect(page).toContain('X-Api-Key');
    expect(page, 'a key in a web address is never shown as the way').not.toMatch(/\?api_?key=/i);
  });

  it('RPT24_GivenThePage_WhenOpened_ThenTheReadEndpointsAndTheEventFeedAreNamed', async () => {
    const o = await open(URL, {});
    const page = text(o.el);
    for (const p of ['/api/v1/kpis', '/api/v1/events']) expect(page, p).toContain(p);
    expect(page).toMatch(/\/api\/v1\/reports\/\{code\}/);
    expect(page).toMatch(/reports\.view/);
    expect(page).toMatch(/reports\.export/);
  });

  it('PLT30_GivenThePage_WhenOpened_ThenItLinksTheWebhooksPage', async () => {
    const o = await open(URL, {});
    expect(links(o.el, /^\/reports\/webhooks$/).length).toBeGreaterThan(0);
  });

  it('PLT29_AC8_GivenASupervisor_WhenOpened_ThenTheSamePageNoTierOrPlanGate', async () => {
    const o = await open(URL, {}, SUPERVISOR_PERMS, ACCESS_SUPERVISOR);
    expect(text(o.el.querySelector('h1'))).toBe('API');
    expect(text(o.el)).not.toMatch(/upgrade|your plan|tier/i);
  });
});
