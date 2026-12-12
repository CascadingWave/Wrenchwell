/**
 * Run 4 R6b planning shapes (forks K120-K128; JSON camelCase): the backlog page, the readiness evaluation, crafts with capacity by craft and
 * the My day answer. Dates are site-local dates; instants are UTC. Optional fields are read tolerantly (K127 names the contract fields; the
 * alternatives the QA fixtures carry are accepted too).
 */

export type BacklogTab = 'ready' | 'planned' | 'on_hold';
export const BACKLOG_TABS: BacklogTab[] = ['ready', 'planned', 'on_hold'];

export interface HardMaxWarning { localDate: string; pmNumber?: string | null; pmName?: string | null }

export interface BacklogItem {
  workOrderId: string;
  number: string;
  title: string;
  assetLabel: string | null;
  locationName: string | null;
  type: string | null;
  typeLabel?: string | null;
  priority: string | null;
  priorityLabel?: string | null;
  dueLocalDate: string | null;
  siteTzId: string | null;
  plannedLocalDate: string | null;
  agingBucket: string | null;
  readiness: { overall: string; reasons: string[] | null; forced?: boolean | null } | null;
  hardMaxWarning: HardMaxWarning | null;
  hardMaxLocalDate?: string | null;
  regulated?: boolean | null;
  pinned?: boolean | null;
  assigneeName: string | null;
  rowVersion: number;
}

export interface BacklogPage {
  items: BacklogItem[];
  total: number;
  page?: number;
  pageSize?: number;
  counts: { ready: number; planned: number; onHold: number } | null;
}

/** The backlog filters (K120 query names). */
export interface BacklogFilters {
  priority: string;
  type: string;
  assignee: string;
  team: string;
  assetClass: string;
  source: string;
  regulated: string;
  ready: string;
}

export const EMPTY_FILTERS: BacklogFilters = { priority: '', type: '', assignee: '', team: '', assetClass: '', source: '', regulated: '', ready: '' };
export const FILTER_KEYS = Object.keys(EMPTY_FILTERS) as (keyof BacklogFilters)[];

/** A saved backlog view in the preference store (key scheduling.backlog.views): its name, tab and filters. */
export interface SavedView { name: string; tab?: BacklogTab; filters: Partial<BacklogFilters> & { tab?: string } }

export const BACKLOG_VIEWS_KEY = 'scheduling.backlog.views';
export const MYDAY_ORDER_KEY = 'scheduling.myday.order';

export interface ReadinessComponent { key: string; state: string; reason: string | null }

export interface ReadinessView {
  workOrderId?: string;
  overall: string;
  forced: boolean;
  forcedReason?: string | null;
  forcedByName?: string | null;
  forcedAt?: string | null;
  siteTzId?: string | null;
  components: ReadinessComponent[];
  reasons?: string[] | null;
}

/** The order of the readiness components (spec 7.8). */
export const READINESS_KEYS = ['asset', 'qualification', 'permit', 'checklist', 'access', 'parts'];

export interface CraftItem { qualificationTypeId?: string; name: string; primary?: boolean; isPrimary?: boolean; retired?: boolean }
export interface CraftPerson { userId: string; name?: string; userName?: string; crafts: CraftItem[] }
export interface CraftCapacity { craft: string; hours?: number; capacity?: number; availableHours?: number; scheduledHours?: number }
export interface CraftsView { people: CraftPerson[]; capacityByCraft: CraftCapacity[] }

/** Available hours of a capacity-by-craft line (K127 hours; K128 capacity on the board; availableHours tolerated). */
export function craftHours(c: CraftCapacity): number {
  return Number(c.hours ?? c.capacity ?? c.availableHours ?? 0);
}

export interface MyDayItem {
  workOrderId: string;
  id?: string;
  number: string;
  title: string;
  assetTag: string | null;
  assetName: string | null;
  locationName: string | null;
  building?: string | null;
  floor?: string | null;
  scheduledStart: string | null;
  siteTzId?: string | null;
  priorityLabel: string | null;
  safety: boolean;
  status: string;
  statusLabel: string | null;
  onHold: boolean;
  overdue?: boolean | null;
  source: string | null;
  pmScheduleNumber?: string | null;
}

export interface MyDayView {
  siteTzId: string | null;
  localDate: string | null;
  order?: string | null;
  items: MyDayItem[];
  reassignedAway?: { workOrderId: string; number: string; title?: string | null }[] | null;
}
