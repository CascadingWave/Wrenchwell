import { Page, expect } from '@playwright/test';
import { apiJson, xsrf } from './support-r2a';
import { items } from './support-r2b';

// Run 3 R4a E2E support (QA): API set-up an administrator does around the checklist screens - the "bar" unit, a published
// template, an order on the seeded asset CWP-01 (North Plant / ... / Pump room) driven to Completed through the API (R4a allows
// API-driven completion: the execute screen is R4b), and the inspection record it produces. Used by run3-r4a.spec.ts and
// run3-failed-requests.spec.ts. API shapes are the R4a contract's (QA assumptions C1-C12 in backend Run3/R4aQa.cs).

export const TEMPLATES = '/api/v1/checklists/templates';
export const WO_TEMPLATES = '/api/v1/checklists/work-order-templates';

export type StepDef = Record<string, unknown> & { stepType: string; label: string };

export function step(stepType: string, label: string, extra: Record<string, unknown> = {}): StepDef {
  return { stepType, label, required: true, beforeStart: false, blockMode: null, repeatPerAsset: false, onFail: 'none', notifyRoleIds: [], notifyUserIds: [], ...extra };
}

/** The "bar" value of acme's Meter unit list (added through the config list API when missing); returns its id. */
export async function barUnit(admin: Page): Promise<string> {
  const lists = await apiJson<{ id: string; name: string; values: { id: string; code: string }[] }[]>(admin, 'GET', '/api/v1/config/lists');
  expect(lists.status).toBe(200);
  const list = lists.body.find((l) => l.name === 'Meter unit');
  expect(list, 'the Meter unit list').toBeTruthy();
  const hit = list!.values.find((v) => v.code === 'bar');
  if (hit) return hit.id;
  const added = await apiJson<{ values: { id: string; code: string }[] }>(admin, 'POST', `/api/v1/config/lists/${list!.id}/values`, { code: 'bar', label: 'bar', sortOrder: null, note: 'E2E pressure unit' });
  expect(added.status, JSON.stringify(added.body)).toBeLessThan(300);
  const again = await apiJson<{ name: string; values: { id: string; code: string }[] }[]>(admin, 'GET', '/api/v1/config/lists');
  return again.body.find((l) => l.name === 'Meter unit')!.values.find((v) => v.code === 'bar')!.id;
}

type TemplateView = { id: string; versions: { id: string; versionNo: number; state: string }[]; rowVersion: number };

/** Creates a template, saves its steps and publishes version 1 (the signed-in page needs checklists.approve); returns ids. */
export async function publishedTemplate(admin: Page, name: string, kind: 'checklist' | 'inspection', steps: StepDef[]): Promise<{ id: string; versionId: string }> {
  const made = await apiJson<TemplateView>(admin, 'POST', TEMPLATES, { name, kind, description: 'E2E template', producesInspectionRecord: kind === 'inspection', attachments: [] });
  expect(made.status, JSON.stringify(made.body)).toBe(201);
  const t = await apiJson<TemplateView>(admin, 'GET', `${TEMPLATES}/${made.body.id}`);
  const versionId = t.body.versions.find((v) => v.state === 'draft')!.id;
  const v = await apiJson<{ rowVersion: number }>(admin, 'GET', `${TEMPLATES}/${made.body.id}/versions/${versionId}`);
  const put = await apiJson<{ rowVersion: number }>(admin, 'PUT', `${TEMPLATES}/${made.body.id}/versions/${versionId}`,
    { changeNote: 'E2E', steps: steps.map((s, i) => ({ ...s, sequence: i + 1 })), safetyItems: [], rowVersion: v.body.rowVersion });
  expect(put.status, JSON.stringify(put.body)).toBe(200);
  const pub = await apiJson(admin, 'POST', `${TEMPLATES}/${made.body.id}/versions/${versionId}/publish`, { rowVersion: put.body.rowVersion });
  expect(pub.status, JSON.stringify(pub.body)).toBe(200);
  return { id: made.body.id, versionId };
}

/** The seeded asset CWP-01 and its location (North Plant / Building A / Floor 1 / Pump room). */
export async function cwp01(page: Page): Promise<{ id: string; tag: string; locationId: string }> {
  const found = await apiJson<unknown>(page, 'GET', '/api/v1/work-orders/asset-search?q=CWP-01');
  expect(found.status).toBe(200);
  const asset = items<{ id: string; tag: string }>(found.body).find((a) => a.tag === 'CWP-01');
  expect(asset, 'the seeded asset CWP-01').toBeTruthy();
  const detail = await apiJson<{ locationId: string }>(page, 'GET', `/api/v1/assets/${asset!.id}`);
  return { id: asset!.id, tag: asset!.tag, locationId: detail.body.locationId };
}

type Lookups = { types: { valueId: string; code: string; label: string }[]; priorities: { valueId: string; code: string }[] };

async function view(page: Page, id: string): Promise<{ status: string; rowVersion: number; number: string }> {
  const res = await apiJson<{ status: string; rowVersion: number; number: string }>(page, 'GET', `/api/v1/work-orders/${id}`);
  expect(res.status, JSON.stringify(res.body)).toBe(200);
  return res.body;
}

export async function move(page: Page, id: string, transition: string): Promise<void> {
  const res = await apiJson(page, 'POST', `/api/v1/work-orders/${id}/transitions`, { transition, rowVersion: (await view(page, id)).rowVersion });
  expect(res.status, `${transition}: ${JSON.stringify(res.body)}`).toBe(200);
}

/**
 * R6a F103 (disclosed edit): the one E2E completion through the API. POST /transitions "complete" answers 409 use_closeout, so the
 * order completes through POST /work-orders/{id}/closeout (backend R6aQa H1-H3, H19): the explicit finding (default nothing_found);
 * when the closeout view says failure data is required, every asset line gets the first active generic code of each required kind
 * with an unknown failure time; what was done above the routine level; the completer's simple signature unless the view says none.
 */
export async function completeViaCloseout(page: Page, id: string, finding = 'nothing_found'): Promise<void> {
  const cv = await apiJson<{ level?: string; failureRequired?: boolean; signatureRequired?: boolean }>(page, 'GET', `/api/v1/work-orders/${id}/closeout`);
  expect(cv.status, JSON.stringify(cv.body)).toBe(200);
  const assetFailures: Record<string, unknown>[] = [];
  if (cv.body.failureRequired) {
    const codes = items<{ id: string; kind: string; code: string; active?: boolean }>((await apiJson<unknown>(page, 'GET', '/api/v1/work-orders/failure-codes')).body)
      .filter((c) => c.active !== false && c.code !== 'other');
    const first = (kind: string) => codes.find((c) => c.kind === kind)?.id ?? null;
    const wo = await apiJson<{ assets?: { lineId: string }[] }>(page, 'GET', `/api/v1/work-orders/${id}`);
    for (const line of wo.body.assets ?? []) {
      assetFailures.push({
        lineId: line.lineId, observedFailureId: first('observed_failure'), causeId: first('cause'), mechanismId: null, failedComponentId: first('failed_component'),
        howDetectedId: first('how_detected'), remedyId: first('remedy'), failureOccurredAt: null, failureTimeUnknown: true,
      });
    }
  }
  const body = {
    finding, whatWasDone: !cv.body.level || cv.body.level === 'routine' ? null : 'Work done as planned', completionNote: null, assetFailures, selfCertReason: null,
    signature: cv.body.signatureRequired === false ? null : { meaning: 'Completed' }, occurredAt: null, lateReason: null,
  };
  const res = await page.request.post(`/api/v1/work-orders/${id}/closeout`, { data: body, headers: { ...(await xsrf(page)), 'X-Client-Operation-Id': crypto.randomUUID() } });
  expect(res.status(), `complete (closeout): ${await res.text()}`).toBeLessThan(300);
}

export type StepView = { id: string; label: string; result: string; rowVersion: number; stepType: string };

export async function steps(page: Page, workOrderId: string): Promise<{ progress: { done: number; total: number }; all: StepView[] }> {
  const res = await apiJson<{ progress: { done: number; total: number }; groups: { steps: StepView[] }[] }>(page, 'GET', `/api/v1/work-orders/${workOrderId}/steps`);
  expect(res.status, JSON.stringify(res.body)).toBe(200);
  return { progress: res.body.progress, all: res.body.groups.flatMap((g) => g.steps) };
}

export async function record(page: Page, workOrderId: string, s: StepView, result: string, value: string | null = null): Promise<void> {
  const res = await apiJson(page, 'PUT', `/api/v1/work-orders/${workOrderId}/steps/${s.id}`,
    { result, value, choiceValue: null, photoIds: [], note: null, skipReason: null, occurredAt: null, lateReason: null, rowVersion: s.rowVersion });
  expect(res.status, `${s.label}: ${JSON.stringify(res.body)}`).toBe(200);
}

/**
 * An inspection on CWP-01 completed through the API: a published inspection template (pressure in bar, range 0-10; a check
 * step), an order on CWP-01 with it, approved, started (the administrator becomes the assignee), steps recorded (7.125 bar and a
 * pass), completed. Returns the order and its one inspection record.
 */
export async function completedInspection(admin: Page, stamp: string): Promise<{ workOrderId: string; number: string; recordId: string; tag: string }> {
  const bar = await barUnit(admin);
  const t = await publishedTemplate(admin, `E2E R4a pump inspection ${stamp}`, 'inspection', [
    step('number', 'Discharge pressure', { unitValueId: bar, minValue: 0, maxValue: 10, repeatPerAsset: true }),
    step('check', 'Coupling guard secure', { repeatPerAsset: true }),
  ]);
  const asset = await cwp01(admin);
  const lk = await apiJson<Lookups>(admin, 'GET', '/api/v1/work-orders/lookups');
  const type = lk.body.types.find((x) => x.code === 'routine_pm') ?? lk.body.types[0];
  const priority = lk.body.priorities.find((p) => p.code === 'routine') ?? lk.body.priorities[0];
  const made = await apiJson<{ id: string; number: string }>(admin, 'POST', '/api/v1/work-orders', {
    title: `E2E R4a inspection ${stamp}`, typeId: type.valueId, priorityId: priority.valueId, locationId: asset.locationId, assetIds: [asset.id], checklistTemplateIds: [t.id],
  });
  expect(made.status, JSON.stringify(made.body)).toBe(201);
  const id = made.body.id;
  await move(admin, id, 'approve');
  await move(admin, id, 'start');
  for (const s of (await steps(admin, id)).all) await record(admin, id, s, s.stepType === 'number' ? 'done' : 'passed', s.stepType === 'number' ? '7.125' : null);
  await completeViaCloseout(admin, id); // R6a F103 (disclosed edit): was move(admin, id, 'complete')
  const records = await apiJson<unknown>(admin, 'GET', `/api/v1/work-orders/${id}/inspection-records`);
  expect(records.status, JSON.stringify(records.body)).toBe(200);
  const list = items<{ id: string }>(records.body);
  expect(list.length, 'one inspection record').toBe(1);
  return { workOrderId: id, number: made.body.number, recordId: list[0].id, tag: asset.tag };
}
