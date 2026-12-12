import { ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { isRetryableFailure, uuidv7 } from '../work-orders/client-id';
import { rpt } from './reports-strings';

/**
 * Run 6 R1b reporting models (backend Wrenchwell.Modules.Reporting.Contracts/ReportingContracts.cs, camelCase JSON) and the small pure helpers
 * of the screens. The server owns every rule: formula text, allowed actions, RAG words, bounds and cost visibility are shown, never re-derived.
 * Figures that are absent (restricted, no data) render as words, never as 0.
 */

/** The data-ww-form keys of the reporting forms (one constant; Cancel clears its key). */
export const REPORTS_FORMS = {
  version: 'kpi-version-form',
  versionReason: 'kpi-version-reason',
  settings: 'kpi-settings-form',
  target: 'kpi-target-form',
  recompute: 'rpt-recompute-form',
  // Run 6 R2b (RPT-27): the budget form and the budget retire reason form
  budget: 'rpt-budget-form',
  budgetRetire: 'rpt-budget-retire',
  // Run 6 R3b (RPT-19, RPT-22, RPT-02, RPT-04): the dashboard editor and its share form, the builder, the saved-report share form, the alert form
  dashEdit: 'rpt-dash-edit-form',
  dashShare: 'rpt-dash-share-form',
  builder: 'rpt-builder-form',
  share: 'rpt-share-form',
  alert: 'kpi-alert-form',
  // Run 6 R4b (RPT-03, RPT-21, RPT-17, PLT-30, PLT-54): the schedule form, the executive summary send, the packet request, the webhook
  // subscription; the onboarding forms share the prefix "onb-" (ONBOARDING_FORMS below)
  schedule: 'rpt-schedule-form',
  execSend: 'rpt-exec-send-form',
  packet: 'rpt-packet-form',
  webhook: 'wh-subscription-form',
} as const;

/** Run 6 R4b (PLT-54): the onboarding forms, one constant, every key with the prefix "onb-". */
export const ONBOARDING_FORMS = { skip: 'onb-skip-form', headers: 'onb-headers-form' } as const;

export interface ParamSchema {
  name: string; kind: string; min?: number | null; max?: number | null; choices?: string[] | null; defaultValue?: unknown; needsCost?: boolean; nullable?: boolean;
  maxItems?: number | null;
}
export interface KpiCurrent { versionNo: number; effectiveFrom: string; formulaText: string; inclusionRules: string; timeBasis: string; citation: string | null }
export interface KpiPending { versionNo: number; createdBy: string; createdByName: string | null; createdAt: string; effectiveFrom: string }
export interface KpiTargetSummary { value: number; direction: string; siteId: string | null; rag: string | null; ragText: string | null }
export interface KpiLatest {
  value?: number; reasonCode: string | null; periodStart: string; periodEnd: string; asOf: string; versionNo: number; scopeLabel: string;
  /** Run 6 R2 (RPT-08-AC6, AC4): the server's excluded counts, its line built from them, and whether the roll-up spans definition versions. */
  excluded?: Record<string, unknown> | null; excludedText?: string | null; mixedRules?: boolean;
}
export interface KpiListItem {
  code: string; name: string; family: string; unit: string; direction: string; grain: string; needsCost: boolean; computed: boolean; current: KpiCurrent | null;
  pendingDraft: KpiPending | null; target: KpiTargetSummary | null; parameterSchema?: ParamSchema[]; latest?: KpiLatest | null;
}
export interface KpiVersion {
  versionNo: number; status: string; parameters: Record<string, unknown>; formulaText: string; inclusionRules: string; timeBasis: string; effectiveFrom: string;
  effectiveTo: string | null; changeReason: string | null; citation: string | null; createdBy: string; createdByName: string | null; createdAt: string; approvedBy: string | null;
  approvedByName: string | null; approvedAt: string | null; supersededReason: string | null; supersededNote: string | null; rowVersion: number; actions: string[];
  disabledReason: string | null;
}
export interface KpiDefinition {
  code: string; name: string; family: string; unit: string; direction: string; grain: string; needsCost: boolean; computed: boolean; sourceNote: string | null;
  sourceArea: string; sourceVerb: string; current: KpiCurrent | null; versions: KpiVersion[]; parameterSchema?: ParamSchema[];
}
export interface KpiPreview { formulaText: string; inclusionRules: string; timeBasis: string }
export interface KpiSettingVersion { versionNo: number; parameters: Record<string, unknown>; effectiveFrom: string; text: string; createdBy?: string | null; createdByName?: string | null; createdAt?: string | null }
export interface KpiSetting { key: string; kpiCode: string; inForce: KpiSettingVersion | null; pending: KpiSettingVersion | null; live?: boolean }
export interface KpiTarget {
  id: string; kpiCode: string; kpiName: string; siteId: string | null; siteName: string | null; value: number; direction: string; effectiveFrom: string; effectiveTo: string | null;
  note: string | null; setBy: string; setByName: string | null; setAt: string; rowVersion: number; rag: string | null; ragText: string | null;
}
export interface TrendPoint {
  periodStart: string; periodEnd: string; value?: number; numerator?: number; denominator?: number; reasonCode: string | null; versionNo: number | null; computedAt: string | null;
  excluded: Record<string, unknown> | null; rag: string | null; ragText: string | null;
}
export interface TrendTarget { value: number; siteId: string | null; effectiveFrom: string; effectiveTo: string | null }
export interface TrendMarker { versionNo: number; from: string; label: string }
export interface KpiTrend {
  code: string; periodKind: string; siteId: string | null; asOf: string | null; points: TrendPoint[]; target: TrendTarget[]; definitionMarkers: TrendMarker[]; scopeLabel: string;
  restricted: boolean;
  /** Run 6 R2 (RPT-13-AC5, C-04): the window's points carry more than one definition version. */
  mixedRules?: boolean;
}
export interface KpiLive {
  code: string; siteId: string | null; value?: number; numerator?: number; denominator?: number; reasonCode: string | null; versionNo: number; scopeLabel: string; live: boolean;
  computedAt?: string; excluded?: Record<string, unknown> | null; excludedText?: string | null;
}

// ------------------------------------------------------------------------------------------------ Run 6 R2b (ReportingR2Contracts.cs)

/** BudgetVsActualRow: every figure, the percent text and the notes are the SERVER's (variance = actual minus budget, never computed here). */
export interface BudgetVsActualRow {
  category: string; label: string; budgetUsd: number | null; actualUsd: number | null; varianceUsd: number | null; variancePct: number | null; percentText: string | null;
  notSetUp: boolean; noBudget: boolean; partial: boolean; notAvailableOrders: number; note: string | null;
}
export interface BudgetVsActual {
  siteId: string | null; siteName: string | null; periodStart: string; periodEnd: string; grain: string; live: boolean; notSetUp: boolean; rows: BudgetVsActualRow[];
  excludedOrders: number; coverage: string | null; kpiCode: string | null; versionNo: number | null; computedAt: string | null;
}
export interface ReportBudget {
  id: string; siteId: string; siteName: string | null; periodStart: string; category: string; assetClassId: string | null; amountUsd: number | null; note: string | null;
  setBy: string; setByName: string | null; setAt: string; retiredAt: string | null; retiredBy: string | null; retiredReason: string | null; rowVersion: number;
}
export interface DqKind { kind: string; label: string; open: number; oldestDays: number | null; link: string | null }
export interface DqSite { siteId: string; siteName: string; open: number }
export interface DqAgeBucket { key: string; label: string; open: number }
export interface DqMeasure { key: string; label: string; count: number; excludedText?: string | null; link?: string | null }
export interface DqNotSetUp { key: string; title: string; label: string; module: string | null }
export interface DataQualityDashboard {
  asOf: string | null; live: boolean; open: number; acknowledged: number; byKind: DqKind[]; bySite: DqSite[]; ageBuckets: DqAgeBucket[]; measures?: DqMeasure[] | null;
  notSetUp: DqNotSetUp[]; trend: KpiTrend | null; trendLabel: string | null; emptyText: string | null; listLink: string | null;
}
export interface ComplianceReportItem { code: string; title: string; available: boolean; reason: string | null; module: string | null; sourceArea: string; sourceVerb: string }
export interface ReportColumn { key: string; label: string; type: string; cost: boolean }
export interface ReportRun {
  code: string; title: string; available: boolean; live: boolean; siteId: string | null; columns: ReportColumn[]; rows: Record<string, unknown>[]; total: number;
  truncated: boolean; page: number; pageSize: number; maxRows: number; summary: Record<string, unknown> | null; emptyText: string | null;
  /** Run 6 R3 (ReportRunResult.Notice): the server's cost-hidden and print-cap line, shown verbatim. */
  notice?: string | null;
  /** Run 14 R7 (REF-67): the definition's formula and rules text (refrigerant reports; absent on other reports). */
  formulaText?: string | null;
  rulesText?: string | null;
  /** Run 15 R8 (FDA-54): the definition version the pack states for the definition (absent or null when none). */
  definitionVersion?: string | null;
}

/** Budgets need the server's decision (K304: reports.administer AND cost access); an older server without the field: the same rule from its parts. */
export function budgetsAllowed(v: { budgets?: boolean; draftKpi: boolean; viewCosts: string } | null | undefined): boolean {
  if (!v) return false;
  return typeof v.budgets === 'boolean' ? v.budgets : v.draftKpi === true && v.viewCosts !== 'none';
}

/** A link of the server ("/assets/data-quality?kind=x") split for routerLink (path and query parameters). */
export function linkParts(url: string | null | undefined): { path: string; query: Record<string, string> } | null {
  if (!url || !url.startsWith('/')) return null;
  const [path, q] = url.split('?');
  const query: Record<string, string> = {};
  for (const [k, v] of new URLSearchParams(q ?? '')) query[k] = v;
  return { path, query };
}

/** Money as printed on the reporting screens: a sign, a thousands comma and two decimals (the figure is the server's). */
export function formatMoney(v: number): string {
  const n = new Intl.NumberFormat('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(Math.abs(v));
  return v < 0 ? `-${n}` : n;
}

/** A percent as printed: one or two decimals and %, with its sign. */
export function formatPct(v: number): string {
  const n = new Intl.NumberFormat('en-US', { minimumFractionDigits: 1, maximumFractionDigits: 2 }).format(Math.abs(v));
  return `${v < 0 ? '-' : v > 0 ? '+' : ''}${n}%`;
}

/** One client operation id per attempt (X-Client-Operation-Id): a retry of the same body after a lost answer reuses it. */
export class OpAttempt {
  private id: string | null = null;
  private body = '';

  op(body: unknown): string {
    const b = JSON.stringify(body ?? {});
    if (b !== this.body) {
      this.id = null;
      this.body = b;
    }
    return (this.id ??= uuidv7());
  }

  done(x?: { status: number } | null): void {
    if (x && isRetryableFailure(x)) return;
    this.id = null;
    this.body = '';
  }
}

export function codeOf(x: ApiError): string {
  const b = (x.body && typeof x.body === 'object' ? x.body : {}) as Record<string, unknown>;
  return typeof b['code'] === 'string' ? (b['code'] as string) : '';
}

/** The server's detail (the problem body), else the fallback. */
export function detailOf(x: ApiError, fallback: string): string {
  const b = (x.body && typeof x.body === 'object' ? x.body : {}) as Record<string, unknown>;
  return x.problem?.detail || (typeof b['detail'] === 'string' ? (b['detail'] as string) : '') || fallback;
}

/** Field errors keyed for the forms: camelCase names; "parameters.<name>" becomes "p.<name>". */
export function fieldErrors(x: ApiError): Record<string, string> {
  const out: Record<string, string> = {};
  for (const [k, v] of Object.entries(x.fieldErrors())) {
    const key = k.charAt(0).toLowerCase() + k.slice(1);
    out[/^parameters\./i.test(key) ? `p.${key.slice('parameters.'.length)}` : key] = v;
  }
  return out;
}

export const directionWord = (d: string | null | undefined) => (d ? (rpt.directions[d] ?? d) : rpt.common.none);
export const familyWord = (f: string) => rpt.families[f] ?? humanize(f);
export const unitWord = (u: string) => rpt.units[u] ?? u;
export const paramLabel = (name: string) => rpt.params[name] ?? humanize(name);
export const humanize = (s: string) => (s ? s.charAt(0).toUpperCase() + s.slice(1).replace(/_/g, ' ') : s);

/** A number in the KPI's unit (USD with cents, percent with one decimal). */
export function formatValue(v: number, unit: string): string {
  if (unit === 'usd') return `${new Intl.NumberFormat('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(v)} USD`;
  if (unit === 'percent') return `${new Intl.NumberFormat('en-US', { maximumFractionDigits: 1 }).format(v)}%`;
  const n = new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 }).format(v);
  if (unit === 'hours') return `${n} h`;
  return n;
}

/** "YYYY-MM-DD HH:mm <zone>" in the given time zone (the organization's or site's zone). */
export function formatWhen(iso: string | null | undefined, zone: string): string {
  if (!iso) return rpt.common.none;
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso;
  try {
    const parts = new Intl.DateTimeFormat('en-US', { timeZone: zone, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23', timeZoneName: 'short' })
      .formatToParts(d);
    const p = (t: string) => parts.find((x) => x.type === t)?.value ?? '';
    return `${p('year')}-${p('month')}-${p('day')} ${p('hour')}:${p('minute')} ${p('timeZoneName')}`.trim();
  } catch {
    return iso;
  }
}

export const formatDate = (iso: string | null | undefined, zone: string) => (iso ? formatWhen(iso, zone).slice(0, 10) : rpt.common.none);

// ------------------------------------------------------------------------------------------------ parameter fields (draft and settings forms)

export interface ParamField {
  name: string; kind: string; label: string; min: number | null; max: number | null; choices: string[] | null; nullable: boolean; hint: string | null;
}

function inferKind(v: unknown): string {
  if (typeof v === 'boolean') return 'bool';
  if (typeof v === 'number') return Number.isInteger(v) ? 'int' : 'decimal';
  if (Array.isArray(v)) return v.every((x) => typeof x === 'number') ? 'int_list' : 'text_list';
  return 'text';
}

/**
 * The fields of a parameter set: from the server's parameterSchema when present (kind, bounds, choices), else inferred from the values of the
 * version in force. A cost parameter the server left out (no cost right) is not drafted.
 */
export function paramFields(schema: ParamSchema[] | null | undefined, current: Record<string, unknown>): ParamField[] {
  if (schema?.length) {
    return schema.filter((s) => !s.needsCost || s.name in current).map((s) => {
      const min = s.min ?? null;
      const max = s.max ?? null;
      const list = s.kind === 'int_list' || s.kind === 'text_list';
      const hint = list ? rpt.listHint : min !== null && max !== null ? fmt(rpt.boundsHint, { min, max }) : null;
      return { name: s.name, kind: s.kind, label: paramLabel(s.name), min, max, choices: s.choices ?? null, nullable: !!s.nullable, hint };
    });
  }
  return Object.entries(current).map(([name, v]) => {
    const kind = inferKind(v);
    return { name, kind, label: paramLabel(name), min: null, max: null, choices: null, nullable: v === null, hint: kind.endsWith('_list') ? rpt.listHint : null };
  });
}

/** A parameter value as the text of its field. */
export function paramText(v: unknown): string {
  if (v === null || v === undefined) return '';
  if (Array.isArray(v)) return v.join(', ');
  return String(v);
}

/** The typed value of a field's text (the server validates; a value that does not parse is sent as typed so the server names the problem). */
export function paramValue(kind: string, text: string): unknown {
  const t = text.trim();
  if (kind === 'bool') return t === 'true';
  if (kind === 'int' || kind === 'decimal') {
    if (t === '') return null;
    const n = Number(t);
    return Number.isFinite(n) ? n : t;
  }
  if (kind === 'int_list' || kind === 'text_list') {
    const items = t.split(',').map((x) => x.trim()).filter((x) => x !== '');
    return kind === 'int_list' ? items.map((x) => (Number.isFinite(Number(x)) ? Number(x) : x)) : items;
  }
  return text;
}

export function paramsFrom(fields: ParamField[], texts: Record<string, string>): Record<string, unknown> {
  const out: Record<string, unknown> = {};
  for (const f of fields) out[f.name] = paramValue(f.kind, texts[f.name] ?? '');
  return out;
}

export function textsOf(fields: ParamField[], values: Record<string, unknown>, schema?: ParamSchema[] | null): Record<string, string> {
  const out: Record<string, string> = {};
  for (const f of fields) {
    const v = f.name in values ? values[f.name] : schema?.find((s) => s.name === f.name)?.defaultValue;
    out[f.name] = f.kind === 'bool' ? String(v === true) : paramText(v);
  }
  return out;
}
