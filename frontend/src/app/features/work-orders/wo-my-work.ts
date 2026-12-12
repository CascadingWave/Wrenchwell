import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { tec } from '../../core/strings/technician';
import { Preferences } from '../../shell/preferences';
import { Toast } from '../../shell/toast';
import { localTimeOf, weekdayIndex } from '../scheduling/pln-models';
import { MYDAY_ORDER_KEY, MyDayItem, MyDayView } from '../scheduling/pln-models-r6b';
import { pl7 } from '../scheduling/pln-strings-r6b';
import { StateBanner } from '../../shell/ui';
import { itemsOf } from '../checklists/models';
import { WOM_MY_WORK_FILTER_FORM } from './form-keys';
import { WorkOrderView, problemCode, problemDetail, statusText } from './models';
import { MY_WORK_TABS, MyWorkItem, MyWorkTab, rowAsset } from './models-r4b';

/**
 * scr-wom-my-work (/work/my; WOM-09 AS2, WOM-16, MOB-26; WorkOrders spec 9.1, contract F66): tabs Assigned to me (default),
 * Unassigned for me (the pickable queue: Take this job) and Recently done, read from GET /work/my?tab= (QA assumption D11).
 * Large rows: number and title (a link to /work/:id), status, asset, location, priority, due, safety and Overdue in words.
 * Take this job posts the R3b pick; 409 wo_already_taken shows the server's "Already taken by <name>" and the queue is read
 * again; a qualification warning sends the person to the work order, where the pick dialog asks for a reason. The search
 * narrows the loaded list (number, title or asset). Phone first: no sideways scroll at 320 px, every control 44 px high.
 * Run 4 R6b (scr-pln-myday, PLN-07, spec 7.9, K122, K127): for scheduling.view holders the page opens with My day above the Run 3 tabs:
 * GET /scheduling/my-day?order=time|location (today's site-local orders assigned to the person or their crew, overdue ones, PM orders only
 * inside their lead window, in the server's order), each row with the start time and the site zone, asset, location, title, priority,
 * safety badge and status, an on-hold order dimmed. The Time / Location order is remembered per person (preference scheduling.myday.order).
 * Refresh reads it again; an order reassigned away disappears with a notice. Online only: when the connection is lost the rows are not
 * shown, the section says "Not up to date" and offers Refresh (the shell banner says the browser is offline). The Run 3 names are kept.
 */
@Component({
  selector: 'ww-wo-my-work',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0;max-width:760px}
    .ww-mw-tabs{display:flex;flex-wrap:wrap;border-bottom:1px solid var(--ww-border);margin-bottom:var(--ww-s3)}
    .ww-mw-tabs button{all:unset;box-sizing:border-box;display:inline-flex;align-items:center;min-height:44px;padding:0 var(--ww-s3);color:var(--ww-ink);cursor:pointer;border-bottom:3px solid transparent}
    .ww-mw-tabs button[aria-selected="true"]{color:var(--ww-brand-dark);font-weight:600;border-bottom-color:var(--ww-brand-dark)}
    .ww-mw-tabs button:focus-visible{outline:2px solid var(--ww-focus);outline-offset:-2px}
    .ww-mw-list{list-style:none;margin:0;padding:0}
    .ww-mw-row{background:var(--ww-surface);border:1px solid var(--ww-border);border-radius:var(--ww-r2);padding:var(--ww-s3);margin-bottom:var(--ww-s3)}
    .ww-mw-row p{margin:0 0 var(--ww-s1);overflow-wrap:anywhere}
    .ww-mw-row a.ww-mw-open{display:inline-flex;align-items:center;min-height:44px;font-weight:600}
    .ww-mw-search{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-end}
    .ww-mw-search .ww-field{flex:1 1 200px;min-width:0}
    .ww-md{margin-bottom:var(--ww-s4)}
    .ww-md h2{margin:0 0 var(--ww-s2)}
    .ww-md-bar{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-end;margin-bottom:var(--ww-s3)}
    .ww-md-bar .ww-seg label{min-height:44px;padding:0 var(--ww-s3)}
    .ww-md-bar fieldset{border:0;margin:0;padding:0;min-width:0}
    .ww-md-bar legend{font-size:.875rem;color:var(--ww-mid);margin-bottom:2px}
    .ww-mw-row--hold{opacity:.62}
    .ww-md-time{font-weight:700}
  `],
  template: `
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (canMyDay) {
      <section class="ww-md" aria-labelledby="md-h">
        <h2 id="md-h">{{ m.section }}</h2>
        @if (dayLine(); as dl) { <p class="ww-muted">{{ dl }}</p> }
        <div class="ww-md-bar">
          <fieldset><legend>{{ m.order }}</legend>
            <div class="ww-seg" role="radiogroup" [attr.aria-label]="m.order">
              <label for="md-o-time"><input type="radio" id="md-o-time" name="md-order" value="time" [checked]="order() === 'time'" (change)="setOrder('time')" />{{ m.time }}</label>
              <label for="md-o-loc"><input type="radio" id="md-o-loc" name="md-order" value="location" [checked]="order() === 'location'" (change)="setOrder('location')" />{{ m.location }}</label>
            </div></fieldset>
          <button type="button" class="ww-btn" [disabled]="dayLoading()" (click)="loadDay()">{{ m.refresh }}</button>
        </div>
        @if (stale()) {
          <div class="ww-banner ww-banner--unavailable" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
            <div><h3>{{ m.offlineTitle }}</h3><p>{{ m.offlineBody }}</p></div></div>
        } @else {
          @if (reassigned().length) {
            <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
              <div><h3>{{ m.reassignedTitle }}</h3>@for (x of reassigned(); track x.workOrderId) { <p>{{ reassignedText(x) }}</p> }</div></div>
          }
          @if (dayError(); as e) {
            <ww-state [error]="e" [what]="m.what" (retry)="loadDay()" />
          } @else if (day(); as d) {
            @if (!d.items.length) {
              <div class="ww-empty"><h3>{{ m.empty }}</h3><p>{{ m.emptyBody }}</p></div>
            } @else {
              <ul class="ww-mw-list" [attr.aria-label]="m.section">
                @for (r of d.items; track r.workOrderId) {
                  <li class="ww-mw-row" [class.ww-mw-row--hold]="r.onHold">
                    <p><span class="ww-md-time">{{ startText(r, d) }}</span> <span class="ww-chip ww-chip--info">{{ dayStatus(r) }}</span>
                      @if (r.overdue) { <span class="ww-chip ww-chip--danger">{{ m.overdue }}</span> }
                      @if (r.safety) { <span class="ww-chip ww-chip--warning">{{ m.safety }}</span> }</p>
                    <p><a class="ww-mw-open" [routerLink]="['/work', r.workOrderId]">{{ r.number }}</a> <strong>{{ r.title }}</strong></p>
                    <p class="ww-muted">{{ dayDetails(r) }}</p>
                  </li>
                }
              </ul>
              <p class="ww-hint">{{ dayCount(d) }}</p>
            }
          } @else {
            <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ m.loading }}</div></div>
          }
        }
      </section>
    }
    <form class="ww-form ww-mw-search" role="search" [attr.data-ww-form]="filterKey" [attr.aria-label]="s.filter" (submit)="$event.preventDefault()">
      <div class="ww-field"><label for="mw-q">{{ s.search }} <span class="ww-req">{{ c.opt }}</span></label>
        <input class="ww-input" id="mw-q" name="mw-q" type="search" maxlength="200" [placeholder]="s.searchHint" [value]="q()" (input)="q.set($any($event.target).value)" /></div>
    </form>
    <div class="ww-mw-tabs" role="tablist" [attr.aria-label]="s.tabs">
      @for (t of tabs; track t) {
        <button type="button" role="tab" [id]="'mw-tab-' + t" aria-controls="mw-panel" [attr.aria-selected]="tab() === t" [attr.tabindex]="tab() === t ? 0 : -1"
          (click)="choose(t)" (keydown)="tabKey($event)">{{ tabLabel(t) }}</button>
      }
    </div>
    <div id="mw-panel" role="tabpanel" [attr.aria-labelledby]="'mw-tab-' + tab()">
      @if (refusal(); as r) {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2 id="mw-refusal-h" tabindex="-1">{{ r.title }}</h2><p>{{ r.body }}</p>
            @if (r.open) { <div class="ww-actions"><a class="ww-btn" [routerLink]="['/work-orders', r.open]">{{ s.openOrder }}</a></div> }</div></div>
      }
      @if (loadError(); as e) {
        <ww-state [error]="e" [what]="s.errorWhat" [whatData]="s.what" (retry)="load()" />
      } @else if (loading()) {
        <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
      } @else if (!shown().length) {
        @if (q().trim() && rows().length) {
          <div class="ww-empty"><h2>{{ s.noResults }}</h2><p>{{ s.noResultsBody }}</p>
            <div class="ww-actions ww-empty-actions"><button type="button" class="ww-btn" (click)="q.set('')">{{ s.clear }}</button></div></div>
        } @else {
          <div class="ww-empty"><h2>{{ emptyTitle() }}</h2><p>{{ emptyBody() }}</p>
            @if (tab() === 'assigned') { <div class="ww-actions ww-empty-actions"><button type="button" class="ww-btn" (click)="choose('unassigned')">{{ s.showUnassigned }}</button></div> }</div>
        }
      } @else {
        <ul class="ww-mw-list">
          @for (r of shown(); track r.id) {
            <li class="ww-mw-row">
              <p><a class="ww-mw-open" [routerLink]="['/work', r.id]">{{ r.number }}</a> <span class="ww-chip ww-chip--info">{{ statusOf(r) }}</span>
                @if (r.overdue) { <span class="ww-chip ww-chip--danger">{{ s.overdue }}</span> }
                @if (r.safetyFlag) { <span class="ww-chip ww-chip--warning">{{ s.safety }}</span> }
                @if (r.assigneeInactive) { <span class="ww-chip ww-chip--warning">{{ s.unassignedFlag }}</span> }</p>
              <p><strong>{{ r.title }}</strong></p>
              <p class="ww-muted">{{ details(r) }}</p>
              @if (tab() === 'unassigned') {
                <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="take(r)">{{ s.take }}</button></div>
              }
            </li>
          }
        </ul>
        <p class="ww-hint">{{ count() }}</p>
      }
    </div>
  `,
})
export class WorkOrderMyWorkPage implements OnInit {
  readonly s = tec.my;
  readonly m = pl7.myday;
  readonly c = tec.common;
  readonly tabs = MY_WORK_TABS;
  readonly filterKey = WOM_MY_WORK_FILTER_FORM;
  private readonly api = inject(Api);
  private readonly toast = inject(Toast);
  private readonly session = inject(Session);
  private readonly prefs = inject(Preferences);
  readonly canMyDay = this.session.can('scheduling.view');

  readonly day = signal<MyDayView | null>(null);
  readonly dayError = signal<ApiError | null>(null);
  readonly dayLoading = signal(false);
  /** The last read got no answer: the rows are not shown until a read succeeds again. */
  readonly lost = signal(false);
  readonly reassigned = signal<{ workOrderId: string; number: string; title?: string | null }[]>([]);
  readonly order = computed<'time' | 'location'>(() => (this.prefs.get<string>(MYDAY_ORDER_KEY, 'time') === 'location' ? 'location' : 'time'));
  readonly stale = computed(() => this.lost() || this.api.down());
  private daySeq = 0;

  readonly tab = signal<MyWorkTab>('assigned');
  readonly q = signal('');
  readonly rows = signal<MyWorkItem[]>([]);
  readonly loading = signal(true);
  readonly loadError = signal<ApiError | null>(null);
  readonly busy = signal(false);
  readonly refusal = signal<{ title: string; body: string; open: string | null } | null>(null);

  readonly shown = computed(() => {
    const q = this.q().trim().toLowerCase();
    if (!q) return this.rows();
    return this.rows().filter((r) => [r.number, r.title, rowAsset(r)].some((t) => (t ?? '').toLowerCase().includes(q)));
  });

  ngOnInit(): void {
    if (this.canMyDay) void this.loadDay();
    void this.load();
  }

  setOrder(o: 'time' | 'location'): void {
    if (o === this.order()) return;
    this.prefs.set(MYDAY_ORDER_KEY, o);
    void this.loadDay();
  }

  async loadDay(): Promise<void> {
    const n = ++this.daySeq;
    this.dayLoading.set(true);
    this.dayError.set(null);
    try {
      const body = await this.api.get<MyDayView>('/scheduling/my-day', { order: this.order() });
      if (n !== this.daySeq) return;
      this.lost.set(false);
      this.reassigned.set(body.reassignedAway ?? []);
      this.day.set({ ...body, items: body.items ?? [] });
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (n !== this.daySeq) return;
      if (x.status === 0) {
        this.lost.set(true);
        this.day.set(null);
        this.reassigned.set([]);
      } else this.dayError.set(x);
    } finally {
      if (n === this.daySeq) this.dayLoading.set(false);
    }
  }

  dayLine(): string {
    const d = this.day();
    if (!d?.localDate) return '';
    return fmt(this.m.today, { day: this.m.weekdays[weekdayIndex(d.localDate)], date: d.localDate, zone: d.siteTzId ?? '' }).trim();
  }

  startText(r: MyDayItem, d: MyDayView): string {
    const zone = r.siteTzId || d.siteTzId || 'UTC';
    return r.scheduledStart ? fmt(this.m.start, { time: localTimeOf(r.scheduledStart, zone), zone }) : this.m.noStart;
  }

  dayStatus = (r: MyDayItem) => (r.onHold ? (r.statusLabel ?? this.m.onHold) : statusText(r.status ?? '', r.statusLabel));
  dayDetails = (r: MyDayItem) => [[r.assetTag, r.assetName].filter(Boolean).join(' '), r.locationName ?? '', r.priorityLabel ?? '',
    r.pmScheduleNumber ? fmt(this.m.pm, { number: r.pmScheduleNumber }) : ''].filter((x) => !!x).join(' - ');
  dayCount = (d: MyDayView) => (d.items.length === 1 ? this.m.countOne : fmt(this.m.count, { n: d.items.length }));
  reassignedText = (x: { number: string; title?: string | null }) => fmt(this.m.reassigned, { number: x.number, title: x.title ?? '' }).replace('  ', ' ');

  tabLabel = (t: MyWorkTab) => (t === 'assigned' ? this.s.tabAssigned : t === 'unassigned' ? this.s.tabUnassigned : this.s.tabRecent);
  statusOf = (r: MyWorkItem) => statusText(r.status ?? '', r.statusLabel);
  count = () => fmt(this.s.caption, { count: this.shown().length });
  emptyTitle = () => (this.tab() === 'assigned' ? this.s.emptyAssigned : this.tab() === 'unassigned' ? this.s.emptyUnassigned : this.s.emptyRecent);
  emptyBody = () => (this.tab() === 'assigned' ? this.s.emptyAssignedBody : this.tab() === 'unassigned' ? this.s.emptyUnassignedBody : this.s.emptyRecentBody);

  details(r: MyWorkItem): string {
    const due = r.dueDate ? fmt(this.s.due, { date: r.dueDate }) : '';
    return [rowAsset(r), r.locationPath ?? r.locationName ?? r.siteName ?? '', r.priorityLabel ?? '', due].filter((x) => !!x).join(' - ');
  }

  choose(t: MyWorkTab): void {
    if (this.tab() === t) return;
    this.tab.set(t);
    this.refusal.set(null);
    void this.load();
  }

  /** Arrow keys, Home and End move between the tabs (the tab pattern). */
  tabKey(e: KeyboardEvent): void {
    const i = this.tabs.indexOf(this.tab());
    const next = e.key === 'ArrowRight' ? (i + 1) % this.tabs.length : e.key === 'ArrowLeft' ? (i + this.tabs.length - 1) % this.tabs.length : e.key === 'Home' ? 0 : e.key === 'End' ? this.tabs.length - 1 : -1;
    if (next < 0) return;
    e.preventDefault();
    this.choose(this.tabs[next]);
    setTimeout(() => document.getElementById('mw-tab-' + this.tabs[next])?.focus());
  }

  async load(): Promise<void> {
    const tab = this.tab();
    this.loading.set(true);
    this.loadError.set(null);
    try {
      const body = await this.api.get<unknown>('/work/my', { tab });
      if (this.tab() === tab) this.rows.set(itemsOf<MyWorkItem>(body));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    } finally {
      this.loading.set(false);
    }
  }

  async take(r: MyWorkItem): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.refusal.set(null);
    try {
      const rowVersion = r.rowVersion ?? (await this.api.get<WorkOrderView>(`/work-orders/${r.id}`)).rowVersion;
      await this.api.post(`/work-orders/${r.id}/pick`, { rowVersion, acknowledgeWarnings: false, reason: null });
      this.toast.show(fmt(this.s.taken, { number: r.number }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const code = problemCode(x);
      if (code === 'qualification_warning') this.refusal.set({ title: this.s.qualTitle, body: this.s.qualBody, open: r.id });
      else this.refusal.set({ title: code === 'wo_already_taken' ? this.s.takenTitle : this.s.takeRefused, body: problemDetail(x) || this.c.notSavedBody, open: null });
      await this.load();
      setTimeout(() => document.getElementById('mw-refusal-h')?.focus());
    } finally {
      this.busy.set(false);
    }
  }
}
