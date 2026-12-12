import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { ApiError } from '../../core/api';
import { prj } from './prj-strings';

/**
 * Run 4 R8 project models (contract J1-J9 of the QA R8 tests; backend ProjectContracts.cs). Money keys are absent without
 * work_orders.view_costs (K148, K155 (6)); partialView carries no count of hidden orders (K154).
 */
export type ProjectState = 'draft' | 'active' | 'on_hold' | 'closed' | 'cancelled';

export interface ProjectMember {
  id: string; number: string; title: string; status: string; statusLabel: string; siteId: string; siteName: string; assetName?: string | null;
  assigneeName?: string | null; dueDate: string | null; overdue: boolean; parentWorkOrderId: string | null;
}

export interface Project {
  id: string; code: string; name: string; description: string | null; state: ProjectState | string; ownerUserId: string; ownerName: string; ownerActive?: boolean;
  siteIds: string[]; siteNames?: string[]; plannedStart: string | null; plannedEnd: string | null; plannedBudgetCost?: number | null; plannedHours: number | null;
  budgetRef: string | null; holdReason: string | null; cancelReason: string | null; activatedAt: string | null; closedAt: string | null;
  closedByName?: string | null; openOrdersAtClose?: number | null; orderCount: number; openOrderCount: number; progressPercent: number | null;
  partialView: boolean; costsVisible?: boolean; rowVersion: number; orders?: ProjectMember[];
}

export interface ProjectRollup {
  projectId: string; costsVisible: boolean; laborCost?: number | null; laborHours: number; otherCost?: number | null; totalCost?: number | null;
  partLineCount?: number; partQuantity?: number; downtimeHours: number; plannedBudgetCost?: number | null; plannedHours: number | null; rateMissing: boolean;
  partialView: boolean; asOf: string;
}

export interface ProjectProgress {
  projectId: string; total: number; open: number; completed: number; closed: number; cancelled: number; overdue: number; percent: number | null; partialView: boolean;
}

export interface WoCandidate { id: string; number: string; title: string; status: string; statusLabel: string; siteId: string; siteName: string; projectId?: string | null }

/** Open member orders: not completed, closed, cancelled or declined (the close dialog lists them; none is closed). */
export const OPEN_STATUSES = ['draft', 'pending_approval', 'approved', 'planned', 'scheduled', 'in_progress', 'on_hold'];
/** Orders that can never join a project. */
export const SEALED_STATUSES = ['closed', 'cancelled', 'declined'];

export function stateWord(s: string): string {
  return prj.states[s] ?? s;
}

export function stateLook(s: string): { tone: string; icon: string } {
  switch (s) {
    case 'active': return { tone: 'success', icon: 'check' };
    case 'on_hold': return { tone: 'warning', icon: 'pause' };
    case 'closed': return { tone: 'info', icon: 'archive' };
    case 'cancelled': return { tone: 'neutral', icon: 'ban' };
    default: return { tone: 'neutral', icon: 'doc' };
  }
}

const money = new Intl.NumberFormat('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const plain = new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 });

/** "3,500.00 USD" (spec 3.8: USD only). */
export const usd = (n: number) => `${money.format(n)} ${prj.common.usd}`;
export const num = (n: number) => plain.format(n);

export function fieldErrors(x: ApiError): Record<string, string> {
  const out: Record<string, string> = {};
  for (const [k, v] of Object.entries(x.fieldErrors())) out[k.charAt(0).toLowerCase() + k.slice(1)] = v;
  return out;
}

export function detailOf(x: ApiError, fallback: string): string {
  const b = (x.body && typeof x.body === 'object' ? x.body : {}) as Record<string, unknown>;
  return x.problem?.detail || (typeof b['detail'] === 'string' ? (b['detail'] as string) : '') || fallback;
}

/** A project state word with its icon (rule 9.3: never colour alone). */
@Component({
  selector: 'ww-prj-state',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<span [class]="'ww-status ww-status--' + look().tone"><svg class="ww-ico" aria-hidden="true" focusable="false"><use [attr.href]="'#i-' + look().icon"></use></svg>{{ word() }}</span>`,
})
export class PrjState {
  readonly state = input.required<string>();
  readonly look = computed(() => stateLook(this.state()));
  readonly word = computed(() => stateWord(this.state()));
}

/** A list body: a bare array or { items }. */
export function itemsOf<T>(body: unknown): T[] {
  if (Array.isArray(body)) return body as T[];
  const items = (body as { items?: unknown } | null)?.items;
  return Array.isArray(items) ? (items as T[]) : [];
}
