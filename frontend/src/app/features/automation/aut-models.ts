import { Injectable, inject, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { instantInZone } from '../scheduling/pm-models';
import { aut } from './aut-strings';

/**
 * Run 4 R7b automation models (K141, K144; camelCase JSON of /api/v1/automation). The shapes follow K144 and the QA spec aut-r7b.spec.ts; the
 * readers tolerate the documented alternatives (an { items } wrapper or a bare array; { state: 'paused' } for the engine).
 */
export const AUT_RULE_FORM = 'aut-rule';
export const AUT_TEST_FORM = 'aut-test';
export const AUT_PAUSE_FORM = 'aut-pause';
export const AUT_RUN_FILTER_FORM = 'aut-run-filter';

export type RuleState = 'draft' | 'enabled' | 'disabled' | 'retired';

export interface AutCondition {
  field: string;
  op: string;
  value: unknown;
}

export interface AutAction {
  kind: string;
  params: Record<string, unknown> | null;
}

export interface AutRuleRow {
  id: string;
  code: string;
  name: string;
  description?: string | null;
  state: RuleState | string;
  priority?: number | null;
  triggerEvent: string;
  triggerEventLabel?: string | null;
  siteIds: string[] | null;
  siteNames?: string[] | null;
  currentVersion: number;
  enabledVersion: number | null;
  lastRunOutcome?: string | null;
  lastRunAt?: string | null;
  needsAttention?: boolean | null;
  rowVersion: number;
}

export interface AutRule extends AutRuleRow {
  conditions: AutCondition[] | null;
  actions: AutAction[] | null;
  cooldownMinutes: number | null;
  includeImports: boolean | null;
  createdByName?: string | null;
  createdAt?: string | null;
}

export interface AutVersion {
  version: number;
  createdAt: string | null;
  createdByName: string | null;
  enabled?: boolean | null;
}

export interface AutTemplate {
  code: string;
  name: string;
  description?: string | null;
  triggerEvent?: string | null;
}

export interface CatalogEvent { code: string; label: string; synthetic?: boolean | null }
export interface CatalogValue { code: string; label: string }
export interface CatalogField { field: string; label: string; type?: string | null; operators: string[]; values?: CatalogValue[] | null }
export interface CatalogOperator { op: string; label: string }
export interface CatalogAction { kind: string; label: string }
export interface CatalogKind { kind: string; label: string }

export interface AutCatalog {
  events: CatalogEvent[];
  conditionFields: CatalogField[];
  operators: CatalogOperator[];
  actions: CatalogAction[];
  notifyRecipients: CatalogKind[];
  assignTargets: CatalogKind[];
  settableFields: { field: string; label: string }[];
  messagePlaceholders: string[];
}

export interface AutEngineState {
  paused: boolean;
  pausedAt: string | null;
  pausedByName: string | null;
  reason: string | null;
}

export interface AutRun {
  id: string;
  ruleId: string;
  ruleCode?: string | null;
  ruleName?: string | null;
  ruleVersion: number | null;
  triggerEvent?: string | null;
  triggerEventLabel?: string | null;
  subjectType?: string | null;
  subjectId?: string | null;
  subjectLabel?: string | null;
  subjectNumber?: string | null;
  siteId?: string | null;
  siteName?: string | null;
  siteTzId?: string | null;
  outcome: string;
  reasonCode?: string | null;
  attempts?: number | null;
  startedAt: string | null;
  finishedAt?: string | null;
}

export interface AutRunAction {
  index: number;
  kind: string;
  state: string;
  label?: string | null;
  description?: string | null;
  result?: unknown;
}

export interface AutRunDetail extends AutRun {
  actions?: AutRunAction[] | null;
}

export interface AutDryRun {
  runId?: string | null;
  outcome?: string | null;
  wouldFire: boolean;
  reasonCode?: string | null;
  conditions?: { label: string; matched: boolean }[] | null;
  actions?: { index?: number; kind?: string; description?: string | null; label?: string | null }[] | null;
}

export interface AutPastEvent {
  id: string;
  label: string;
}

/** Items of a list answer: a bare array or an { items } page. */
export function itemsOf<T>(body: unknown): T[] {
  if (Array.isArray(body)) return body as T[];
  const items = (body as { items?: unknown } | null)?.items;
  return Array.isArray(items) ? (items as T[]) : [];
}

/** The catalog with every list present (missing lists read as empty; settable fields may be bare codes). */
export function catalogOf(body: unknown): AutCatalog {
  const b = (body ?? {}) as Record<string, unknown>;
  const list = <T>(k: string) => (Array.isArray(b[k]) ? (b[k] as T[]) : []);
  const settable = list<unknown>('settableFields').map((x) =>
    typeof x === 'string' ? { field: x, label: x.charAt(0).toUpperCase() + x.slice(1).replace(/_/g, ' ') } : (x as { field: string; label: string }));
  return {
    events: list<CatalogEvent>('events'),
    conditionFields: list<CatalogField>('conditionFields').map((f) => ({ ...f, operators: Array.isArray(f.operators) ? f.operators : [] })),
    operators: list<CatalogOperator>('operators'),
    actions: list<CatalogAction>('actions'),
    notifyRecipients: list<CatalogKind>('notifyRecipients'),
    assignTargets: list<CatalogKind>('assignTargets'),
    settableFields: settable,
    messagePlaceholders: list<string>('messagePlaceholders').filter((x) => typeof x === 'string'),
  };
}

export function engineOf(body: unknown): AutEngineState {
  const b = (body ?? {}) as Record<string, unknown>;
  return {
    paused: b['paused'] === true || b['state'] === 'paused',
    pausedAt: (b['pausedAt'] as string | null) ?? null,
    pausedByName: (b['pausedByName'] as string | null) ?? null,
    reason: (b['reason'] as string | null) ?? null,
  };
}

/** The field errors of a 422 with every path segment's first letter lowercased ("Actions[0].Params.TeamId" -> "actions[0].params.teamId"). */
export function errorsOf(x: ApiError): Record<string, string> {
  const out: Record<string, string> = {};
  for (const [k, v] of Object.entries(x.fieldErrors())) out[k.split('.').map((p) => p.charAt(0).toLowerCase() + p.slice(1)).join('.')] = v;
  return out;
}

export function detailOf(x: ApiError, fallback: string): string {
  const b = (x.body && typeof x.body === 'object' ? x.body : {}) as Record<string, unknown>;
  return x.problem?.detail || (typeof b['detail'] === 'string' ? (b['detail'] as string) : '') || fallback;
}

/** A code in words when no table knows it ("rate_cap" -> "Rate cap"); a raw code is never shown. */
function words(code: string): string {
  const t = code.replace(/[._]/g, ' ').trim();
  return t ? t.charAt(0).toUpperCase() + t.slice(1) : aut.common.dash;
}

export const stateWord = (s: string | null | undefined) => (s ? (aut.states[s] ?? words(s)) : aut.common.dash);
export const outcomeWord = (o: string | null | undefined) => (o ? (aut.outcomes[o] ?? words(o)) : aut.common.dash);
export const reasonWord = (r: string | null | undefined) => (r ? (aut.reasons[r] ?? words(r)) : '');

/** Chip tone and icon of a rule state (icon plus word plus colour, never colour alone). */
export function stateLook(s: string): { tone: string; icon: string } {
  switch (s) {
    case 'enabled': return { tone: 'success', icon: 'check' };
    case 'disabled': return { tone: 'warning', icon: 'lock' };
    case 'retired': return { tone: 'neutral', icon: 'archive' };
    default: return { tone: 'neutral', icon: 'doc' };
  }
}

/** Chip tone and icon of a run outcome. */
export function outcomeLook(o: string): { tone: string; icon: string } {
  switch (o) {
    case 'executed': return { tone: 'success', icon: 'check' };
    case 'failed': return { tone: 'danger', icon: 'alert' };
    case 'throttled': return { tone: 'warning', icon: 'alert' };
    case 'loop_blocked': return { tone: 'warning', icon: 'lock' };
    case 'dry_run': return { tone: 'info', icon: 'pulse' };
    case 'skipped': return { tone: 'neutral', icon: 'close' };
    default: return { tone: 'neutral', icon: 'clock' };
  }
}

export const at = (iso: string | null | undefined, zone: string) => (iso ? instantInZone(iso, zone || 'UTC') : aut.common.dash);

/**
 * The engine state shared by the four screens (PLT-61 AC1 banner; the list's kill switch). Every screen asks for it when it opens. Lazy: only
 * the automation chunk imports it.
 */
@Injectable({ providedIn: 'root' })
export class AutEngine {
  private readonly api = inject(Api);
  readonly state = signal<AutEngineState | null>(null);

  async load(): Promise<void> {
    try {
      this.state.set(engineOf(await this.api.get<unknown>('/automation/engine')));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      // the banner stays off when the state cannot be read; the list's switch then shows no control
    }
  }

  /** POST /automation/engine { paused, reason } (K144); answers the new state (re-read when the answer carries none). */
  async setPaused(paused: boolean, reason: string): Promise<void> {
    const res = await this.api.post<unknown>('/automation/engine', { paused, reason });
    const b = (res ?? {}) as Record<string, unknown>;
    if ('paused' in b || 'state' in b) this.state.set(engineOf(res));
    else await this.load();
  }
}

/** A message carried from one automation screen to the next (the saved banner after "Save rule" or a template opens the new rule). */
@Injectable({ providedIn: 'root' })
export class AutFlash {
  private readonly msg = signal<{ ruleId: string; kind: 'created' | 'saved' } | null>(null);

  set(ruleId: string, kind: 'created' | 'saved'): void {
    this.msg.set({ ruleId, kind });
  }

  take(ruleId: string): 'created' | 'saved' | null {
    const m = this.msg();
    if (!m || m.ruleId !== ruleId) return null;
    this.msg.set(null);
    return m.kind;
  }
}

export const pausedLines = (e: AutEngineState, zone: string): string[] => {
  const out: string[] = [];
  if (e.pausedAt) out.push(e.pausedByName ? fmt(aut.paused.by, { name: e.pausedByName, at: at(e.pausedAt, zone) }) : fmt(aut.paused.byNoName, { at: at(e.pausedAt, zone) }));
  if (e.reason) out.push(fmt(aut.paused.reason, { reason: e.reason }));
  out.push(aut.paused.body);
  return out;
};
