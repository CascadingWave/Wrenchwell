import { Opened, field, set, text } from './reports-spec-kit';

/**
 * Test-only support of the Run 6 R4b specs (QA; imported by *.spec.ts files only, never by a component; extends reports-spec-kit.ts and
 * reports-spec-kit-r3.ts). Fixtures follow the BUILT shapes, which win over the contract and the mockups (camelCase JSON of
 * Modules.Reporting.Contracts/ReportingR4DeliveryContracts.cs and ReportingWebhookContracts.cs, Platform.Contracts/SandboxContracts.cs,
 * Imports.Contracts/OnboardingContracts.cs; routes Api/Endpoints/ReportingEndpointsR4Delivery.cs, ApiSurfaceEndpoints.cs,
 * PlatformR4Endpoints.cs, RecordsEndpoints.cs (packets: POST /exports kind record_packet), OperatorEndpoints.cs (sandboxes)). Server texts are
 * copied from the services (ExecSummaryBuilder title and note, RecordPacketService, ReportScheduleService, WebhookService, SandboxService,
 * OnboardingService). All data is synthetic.
 */

// ------------------------------------------------------------------------------------------------ routes (built)

export const R = '/api/v1/reports';
export const SCHEDULES_URL = `${R}/schedules`;
export const SCHEDULE_URL = (id: string) => `${R}/schedules/${id}`;
export const SCHEDULE_ACTION_URL = (id: string, a: 'pause' | 'resume' | 'retire') => `${R}/schedules/${id}/${a}`;
export const DELIVERIES_URL = `${R}/deliveries`;
export const DELIVERY_FILE_URL = (id: string) => `${R}/deliveries/${id}/file`;
export const EXEC_URL = `${R}/executive-summary`;
export const EXPORTS_URL = '/api/v1/exports';
export const EXPORT_URL = (id: string) => `/api/v1/exports/${id}`;
export const PACKET_FILE_URL = (id: string) => `/api/v1/exports/${id}/file`;
export const PACKET_CANCEL_URL = (id: string) => `/api/v1/exports/${id}/cancel`;
export const WORK_ORDERS_URL = '/api/v1/work-orders';
export const OPENAPI_URL = '/api/v1/openapi.json';
export const WEBHOOKS_URL = '/api/v1/webhooks';
export const WEBHOOK_TYPES_URL = '/api/v1/webhooks/event-types';
export const WEBHOOK_URL = (id: string) => `/api/v1/webhooks/${id}`;
export const WEBHOOK_ACTION_URL = (id: string, a: 'pause' | 'resume' | 'revoke' | 'rotate-secret') => `/api/v1/webhooks/${id}/${a}`;
export const WEBHOOK_DELIVERIES_URL = (id: string) => `/api/v1/webhooks/${id}/deliveries`;
export const SERVICE_ACCOUNTS_URL = '/api/v1/service-accounts';
export const ONBOARDING_URL = '/api/v1/onboarding';
export const ONBOARDING_SKIP_URL = (step: string) => `/api/v1/onboarding/steps/${step}/skip`;
export const ONBOARDING_COMPLETE_URL = '/api/v1/onboarding/complete';
export const IMPORT_TEMPLATES_URL = '/api/v1/imports/templates';
export const SANDBOXES_URL = '/api/v1/operator/sandboxes';
export const SANDBOX_RESET_URL = (id: string) => `/api/v1/operator/sandboxes/${id}/reset`;
export const OPERATOR_TEMPLATES_URL = '/api/v1/operator/templates';
export const OPERATOR_TENANTS_URL = '/api/v1/operator/tenants';

/** data-ww-form keys (binding UI decisions; spec digest (d)); onboarding forms share the prefix "onb-" (one constant, name the Developer's). */
export const FORM_KEYS_R4 = {
  schedule: 'rpt-schedule-form', packet: 'rpt-packet-form', webhook: 'wh-subscription-form', sandbox: 'sbx-create-form',
} as const;
export const ONB_FORM = /^onb-[a-z-]+$/;

/** Exact server texts the screens show verbatim (never re-derived). */
export const EXEC_TITLE = 'Monthly executive summary: October 2026';
export const EXEC_NOTE = 'Figures are the month-end snapshots the dashboards read; nothing is recomputed. Print this page for a paper copy (no PDF is produced).';
export const NO_SNAPSHOT = 'No snapshot for this month';
export const PACKET_ALL_SITES = 'An audit packet needs the records export permission on all sites; yours is limited to named sites.';
export const PACKET_UNSUPPORTED = 'Audit packets are built for work orders in this release (asset and PM schedule packets are listed).';
export const RECIPIENT_INVALID = (id: string) => `Every recipient must be an active user of this organization: ${id}.`;
export const URL_REFUSED = 'Enter an https address of a public host (it is stored for your own tooling; Wrenchwell does not call it).';
export const CONFIRM_MISMATCH = "Type the sandbox's short code to confirm the reset.";
export const SANDBOX_TAKEN = 'That name or short code is already in use. Names and short codes must be unique across the installation.';
export const SECRET = 'whsec_7F3C1A9E5D22B6048A1C9D3EQ4PLMN2X';

// ------------------------------------------------------------------------------------------------ schedules and deliveries

export const recipient = (userId: string, name: string, o: Record<string, unknown> = {}) => ({ userId, name, live: true, removedReason: null, removedAt: null, ...o });

/** ReportScheduleView. */
export function schedule(o: Record<string, unknown> = {}) {
  return {
    id: 'sc-1', name: 'Weekly overdue work orders', kind: 'report_delivery', savedReportId: 'sr-1', dashboardId: null, frequency: 'weekly', dayOfWeek: 1, dayOfMonth: null,
    lastDay: false, timeOfDay: '07:00', format: 'csv', state: 'active', pausedReason: null, ownerUserId: 'u-me', ownerName: 'Avery Admin',
    nextRunLocal: '2026-11-16T07:00:00', lastRunAt: '2026-11-09T13:00:00Z', recipients: [recipient('u-me', 'Avery Admin'), recipient('u-pat', 'Pat Planner')],
    skippedLastRun: 0, skippedText: null, retiredAt: null, retiredReason: null, rowVersion: 1, ...o,
  };
}

export const scheduleList = () => [
  schedule(),
  schedule({ id: 'sc-2', name: 'Daily low stock', frequency: 'daily', dayOfWeek: null, timeOfDay: '06:00', state: 'paused', pausedReason: 'Shutdown week',
    nextRunLocal: null, recipients: [recipient('u-pat', 'Pat Planner')], rowVersion: 3 }),
  schedule({ id: 'sc-3', name: 'Executive summary', kind: 'executive_summary', savedReportId: null, dashboardId: 'd-ops', frequency: 'monthly', dayOfWeek: null, dayOfMonth: 2,
    timeOfDay: '08:00', format: 'print_link', nextRunLocal: '2026-12-02T08:00:00', skippedLastRun: 1, skippedText: '1 recipient skipped',
    recipients: [recipient('u-me', 'Avery Admin'), recipient('u-rho', 'Rhonda Ellis', { live: false, removedReason: 'access_lost', removedAt: '2026-11-02T14:00:00Z' })] }),
];

/** ReportDeliveryView. */
export function delivery(o: Record<string, unknown> = {}) {
  return {
    id: 'dl-1', scheduleId: 'sc-1', scheduleName: 'Weekly overdue work orders', runId: 'run-1', recipientUserId: 'u-me', recipientName: 'Avery Admin',
    periodKey: '2026-11-09T07:00', method: 'csv_file', status: 'delivered', reasonCode: null, rowCount: 37, costIncluded: true, deliveredAt: '2026-11-09T13:00:05Z',
    link: '/reports/deliveries/dl-1', ...o,
  };
}

export const deliveryLog = () => [
  delivery(),
  delivery({ id: 'dl-2', recipientUserId: 'u-pat', recipientName: 'Pat Planner', rowCount: 21, costIncluded: false, link: null }),
  delivery({ id: 'dl-3', recipientUserId: 'u-rho', recipientName: 'Rhonda Ellis', method: null, status: 'skipped_no_access', reasonCode: 'access_lost', rowCount: null,
    costIncluded: false, link: null }),
];

/** ReportPersonView[] of the built recipient picker (GET /reports/people): users only, id and name. */
export const PEOPLE_R4 = [{ id: 'u-me', name: 'Avery Admin' }, { id: 'u-pat', name: 'Pat Planner' }, { id: 'u-sue', name: 'Sue Supervisor' }];

/** SavedReportView[] (the source picker). */
export const SAVED_SOURCES = [
  { id: 'sr-1', name: 'Overdue work orders', dataset: 'ds_work_orders', state: 'active', mine: true, sharedWithMe: false, visibility: 'private', shares: [], rowVersion: 1,
    actions: ['run', 'export', 'edit', 'share', 'retire'] },
  { id: 'sr-2', name: 'Low stock', dataset: 'ds_parts', state: 'active', mine: false, sharedWithMe: true, visibility: 'shared', shares: [], rowVersion: 2, actions: ['run', 'export'] },
];

// ------------------------------------------------------------------------------------------------ executive summary (ExecSummaryView)

export const execTile = (o: Record<string, unknown> = {}) => ({
  code: 'wo.backlog_open', name: 'Open work order backlog', unit: 'count', siteId: null, siteName: null, value: 84, definitionVersion: 1, asOf: '2026-11-01T08:00:00Z',
  reason: null, notice: null, restricted: false, snapshotId: 'sn-1', link: '/reports/kpi/wo.backlog_open/trend', ...o,
});

export function execSummary(o: Record<string, unknown> = {}) {
  return {
    month: '2026-10', title: EXEC_TITLE, siteId: null, scopeLabel: 'All sites', asOf: '2026-11-01T08:00:00Z', asOfText: 'As of 2026-11-01 08:00 UTC',
    tiles: [
      execTile(),
      execTile({ code: 'wo.overdue_count', name: 'Overdue work orders', value: 17, snapshotId: 'sn-2', link: '/reports/kpi/wo.overdue_count/trend' }),
      execTile({ code: 'pm.compliance', name: 'PM compliance', unit: 'percent', value: 91.4, definitionVersion: 2, snapshotId: 'sn-3', link: '/reports/kpi/pm.compliance/trend' }),
      execTile({ code: 'cost.downtime', name: 'Downtime cost', unit: 'usd', value: null, definitionVersion: null, asOf: null, reason: 'restricted', notice: 'Not available for your role',
        restricted: true, snapshotId: null, link: '/reports/kpi/cost.downtime' }),
      execTile({ code: 'wo.schedule_compliance', name: 'Schedule compliance', unit: 'percent', value: null, definitionVersion: null, asOf: null, reason: 'no_data',
        notice: NO_SNAPSHOT, snapshotId: null, link: '/reports/kpi/wo.schedule_compliance' }),
    ],
    printLink: '/reports/executive-summary?month=2026-10', note: EXEC_NOTE, ...o,
  };
}

// ------------------------------------------------------------------------------------------------ audit packets

/** RecordPacketView (GET /exports/{id} of a record packet). */
export function packet(o: Record<string, unknown> = {}) {
  return {
    id: 'pk-1', kind: 'record_packet', entityType: 'work_order', entityId: 'wo-1', state: 'queued', requestedAt: '2026-11-09T14:40:00Z', startedAt: null, finishedAt: null,
    bytes: null, fileCount: null, error: null, sha256: null, ...o,
  };
}

export const READY = (o: Record<string, unknown> = {}) => packet({ state: 'ready', startedAt: '2026-11-09T14:40:10Z', finishedAt: '2026-11-09T14:40:52Z', bytes: 2_516_582,
  sha256: 'a3f1c9e0b7d24f6a8c1e5b3d9f0a2c4e6b8d0f1a3c5e7b9d1f3a5c7e9b1d3f5a', ...o });

/** The work-order lookup the packet form resolves a record number with (GET /work-orders, the list envelope). */
export const WORK_ORDERS = { items: [{ id: 'wo-1', number: 'WO-2026-000445', title: 'Replace drive belt on conveyor 4', status: 'closed', siteId: 's1', siteName: 'Northgate Plant' }],
  total: 1, pageNumber: 1, pageSize: 25 };

// ------------------------------------------------------------------------------------------------ webhooks

export const EVENT_TYPES = [
  { code: 'workorder.closed', label: 'Work order closed', sourcePermission: 'work_orders.view' },
  { code: 'request.created', label: 'Request created', sourcePermission: 'requests.view' },
  { code: 'pm.overdue', label: 'PM overdue', sourcePermission: 'scheduling.view' },
  { code: 'kpi.alert', label: 'KPI alert', sourcePermission: 'reports.view' },
  { code: 'workorder.created', label: 'Work order created', sourcePermission: 'work_orders.view' },
  { code: 'workorder.status_changed', label: 'Work order status changed', sourcePermission: 'work_orders.view' },
];

/** ServiceAccountListItem page (GET /service-accounts). */
export const SERVICE_ACCOUNTS = {
  items: [
    { id: 'sa-1', name: 'erp-bridge', ownerUserId: 'u-me', ownerName: 'Avery Admin', ownerActive: true, status: 'active', scopes: ['reports.view', 'work_orders.view'], activeKeys: 1 },
    { id: 'sa-2', name: 'bi-reader', ownerUserId: 'u-me', ownerName: 'Avery Admin', ownerActive: true, status: 'active', scopes: ['reports.view', 'reports.export'], activeKeys: 1 },
  ],
  total: 2, pageNumber: 1, pageSize: 25,
};

/** WebhookSubscriptionView (never the secret). */
export function subscription(o: Record<string, unknown> = {}) {
  return {
    id: 'wh-1', name: 'Work order closed to ERP bridge', serviceAccountId: 'sa-1', serviceAccountName: 'erp-bridge', eventTypes: ['workorder.closed', 'request.created'],
    siteIds: null, targetUrl: 'https://bridge.example.internal/hooks/wo', secretLast4: 'MN2X', secretVersion: 1, replayWindowSeconds: 300, retryLimit: 5, state: 'active',
    derivedState: 'active', pausedReason: null, revokedAt: null, revokeReason: null, lastPollAt: '2026-11-09T14:02:00Z', lastSeq: 184, lastAckedSeq: 183, openEvents: 1,
    pushAvailable: false, createdAt: '2026-10-04T15:00:00Z', rowVersion: 2, ...o,
  };
}

export const subscriptionList = () => [
  subscription(),
  subscription({ id: 'wh-2', name: 'PM overdue test', eventTypes: ['pm.overdue'], targetUrl: 'https://test.example.internal/x', state: 'revoked', derivedState: 'revoked',
    revokedAt: '2026-10-01T10:00:00Z', revokeReason: 'Test finished', secretLast4: '', openEvents: 0, rowVersion: 4 }),
];

/** WebhookSecretShown (create and rotate: the one answer that carries the secret). */
export const secretShown = (o: Record<string, unknown> = {}) => ({ id: 'wh-new', secret: SECRET, secretVersion: 1,
  subscription: subscription({ id: 'wh-new', name: 'E2E bridge', eventTypes: ['workorder.closed'], secretLast4: SECRET.slice(-4), rowVersion: 1, openEvents: 0 }), ...o });

/** WebhookDeliveryView[] (GET /webhooks/{id}/deliveries): the pull log of served ranges, never a payload. */
export const pullLog = () => [
  { id: 'wd-1', outcome: 'served', eventSeq: null, fromSeq: 185, toSeq: 190, eventCount: 6, at: '2026-11-09T14:02:00Z', reason: null },
  { id: 'wd-2', outcome: 'acknowledged', eventSeq: null, fromSeq: 180, toSeq: 184, eventCount: 5, at: '2026-11-09T13:30:00Z', reason: null },
  { id: 'wd-3', outcome: 'withheld_scope', eventSeq: 179, fromSeq: null, toSeq: null, eventCount: 1, at: '2026-11-09T13:00:00Z', reason: 'account lost work_orders.view' },
];

// ------------------------------------------------------------------------------------------------ sandboxes (operator)

/** SandboxListItem[]. */
export const sandboxList = () => [
  { id: 'sb-1', code: 'training-a', name: 'Training sandbox A', parentCode: 'acme', status: 'active', seedState: 'ready', createdAt: '2026-10-02T15:00:00Z',
    lastResetAt: '2026-11-03T15:00:00Z', replacedById: null },
  { id: 'sb-2', code: 'demo-prospects', name: 'Demo for prospects', parentCode: null, status: 'provisioning', seedState: 'resetting', createdAt: '2026-11-05T15:00:00Z',
    lastResetAt: null, replacedById: null },
];

/** TemplateRow[] (GET /operator/templates; the list carries no kind: a production template is refused by the server, 422 sandbox_template_invalid). */
export const OP_TEMPLATES = [
  { id: 'tp-sbx', name: 'Standard plant sandbox', version: 1, active: true, updatedAt: '2026-11-01T10:00:00Z' },
  { id: 'tp-prod', name: 'Standard manufacturing', version: 3, active: true, updatedAt: '2026-10-01T10:00:00Z' },
];

/** SandboxResult (create and reset: the first administrator's accept path is shown once). */
export const sandboxResult = (o: Record<string, unknown> = {}) => ({ id: 'sb-new', code: 'training-b', status: 'active', seedState: 'ready', replacesId: null,
  firstAdminAcceptPath: '/invitation#tok-sbx-1', firstAdminInvitationExpiresAt: '2026-11-16T15:00:00Z', ...o });

// ------------------------------------------------------------------------------------------------ onboarding (OnboardingView)

const STEPS = ['locations', 'asset_classes', 'assets', 'people', 'parts', 'vendors', 'review'] as const;
export const STEP_LABELS = ['Locations', 'Asset classes', 'Assets', 'People', 'Parts', 'Vendors', 'Review and finish'];

export function onboarding(states: Partial<Record<(typeof STEPS)[number], string>> = {}, o: { current?: number; rowVersion?: number; state?: string } = {}) {
  const rv = o.rowVersion ?? 1;
  const st = (k: (typeof STEPS)[number]) => states[k] ?? (k === 'assets' ? 'blocked' : k === 'review' ? 'blocked' : 'ready');
  return {
    sequence: { id: 'ob-1', state: o.state ?? 'draft', currentStep: o.current ?? 1, startedAt: '2026-11-08T20:20:00Z', completedAt: null, rowVersion: rv },
    steps: STEPS.map((k, i) => ({
      id: k, kind: k, position: i + 1, state: st(k), batchId: st(k) === 'committed' ? `b-${k}` : null, rowsTotal: st(k) === 'committed' ? 12 : null,
      rowsOk: st(k) === 'committed' ? 12 : null, rowsError: st(k) === 'committed' ? 0 : null, skippedReason: st(k) === 'skipped' ? 'Not needed yet' : null, needs: null,
      blockedBy: k === 'assets' && st(k) === 'blocked' ? ['locations', 'asset_classes'].filter((x) => !['committed', 'skipped'].includes(states[x as 'locations'] ?? 'ready')) : [],
      link: k === 'people' ? '/admin/users' : null, rowVersion: rv,
    })),
    rowVersion: rv, asOf: '2026-11-09T16:00:00Z',
  };
}

export const NO_ONBOARDING = { sequence: null, steps: [], rowVersion: null, asOf: '2026-11-09T16:00:00Z' };

export const IMPORT_TEMPLATES = [
  { kind: 'locations', label: 'Locations', requiredColumns: ['location_code', 'name', 'site'], optionalColumns: ['parent_code', 'time_zone'], canImport: true, order: 2 },
  { kind: 'asset_classes', label: 'Asset classes', requiredColumns: ['code', 'name'], optionalColumns: [], canImport: true, order: 1 },
];

// ------------------------------------------------------------------------------------------------ small helpers

/** Picks people in a recipients picker (a multi-select, a listbox of checkboxes or a search box with options) by name. */
export function pickPeople(f: ParentNode, label: RegExp, names: string[]): void {
  const sel = field(f, label) as HTMLSelectElement | null;
  if (sel && sel.tagName === 'SELECT') {
    for (const o of [...sel.options]) o.selected = names.some((n) => text(o).startsWith(n));
    sel.dispatchEvent(new Event('change', { bubbles: true }));
    return;
  }
  for (const name of names) {
    const l = [...f.querySelectorAll('label')].find((x) => text(x).startsWith(name));
    const c = (l?.querySelector('input') ?? (l?.getAttribute('for') ? document.getElementById(l.getAttribute('for')!) : null)) as HTMLInputElement | null;
    if (!c) throw new Error(`no person ${name} in the picker`);
    if (!c.checked) c.click();
  }
}

/** Ticks a checkbox by its label text (exact start). */
export function checkBox(root: ParentNode, name: string): void {
  const l = [...root.querySelectorAll('label')].find((x) => text(x).startsWith(name));
  const c = (l?.querySelector('input') ?? (l?.getAttribute('for') ? document.getElementById(l.getAttribute('for')!) : null)) as HTMLInputElement | null;
  if (!c) throw new Error(`no checkbox ${name}`);
  if (!c.checked) c.click();
}

/** Fills a field when the screen shows it (fields the contract leaves to the Developer). */
export function fillIfShown(root: ParentNode, label: RegExp, value: string): void {
  const c = field(root, label);
  if (c) set(c, value);
}

/** The dialog when one is open, else the page. */
export const dialogOr = (o: Opened) => (document.querySelector('[role="dialog"], dialog') as HTMLElement | null) ?? o.el;
