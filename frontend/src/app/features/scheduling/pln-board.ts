import { CdkDrag, CdkDragDrop, CdkDropList, CdkDropListGroup } from '@angular/cdk/drag-drop';
import { ChangeDetectionStrategy, Component, ElementRef, OnInit, computed, inject, input, output, signal, viewChild } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { todayIn } from '../assets/models';
import { uuidv7 } from '../work-orders/client-id';
import { SiteOption, sitesOf } from './models';
import {
  BoardCapacity, BoardCard, BoardResponse, BoardRow, BoardRows, BoardView, SchedulePreview, addDays, hoursText, instantOf, localDateOf, localTimeOf, problemBody, weekdayIndex,
} from './pln-models';
import { PlnSchedule, SchedulePrefill } from './pln-schedule';
import { pl6 } from './pln-strings';
import { pl7 } from './pln-strings-r6b';

const NARROW_QUERY = '(max-width: 759px)';
const TERMINAL = ['completed', 'closed', 'cancelled', 'declined'];

const isDateColumn = (col: string) => /^\d{4}-\d{2}-\d{2}$/.test(col);
const hourOf = (col: string) => (col.includes('T') ? col.split('T')[1] : col).slice(0, 5);

function narrowNow(): boolean {
  if (typeof window === 'undefined') return false;
  const byQuery = typeof window.matchMedia === 'function' ? !!window.matchMedia(NARROW_QUERY)?.matches : false;
  return window.innerWidth < 760 || byQuery;
}

/**
 * One card of scr-pln-board: number, title, priority, safety badge, break-in badge, hard-max chip, readiness chip, "no estimate" label and the
 * card's "Schedule to..." action. The card is focusable; Enter on it opens the Schedule-to dialog (the keyboard path, spec 7.4). Dragging is
 * the board's: the board puts cdkDrag on this element in the grid and the tray (never below 760 px).
 */
@Component({
  selector: 'ww-pln-card',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'pln-card', tabindex: '0', '[class.pln-card--locked]': '!canMove()', '(keydown)': 'key($event)' },
  styles: [`
    :host{display:block;border:1px solid var(--ww-border);border-left:4px solid var(--ww-brand-strong);border-radius:6px;padding:4px 6px;margin:4px 0;
      background:var(--ww-surface);overflow-wrap:anywhere;cursor:grab}
    :host(.pln-card--locked){cursor:default}
    :host(:focus){outline:2px solid var(--ww-focus);outline-offset:1px}
    :host(.cdk-drag-preview){box-shadow:var(--ww-elev)}
    :host(.cdk-drag-placeholder){opacity:.4}
    .pln-title{display:block}
    .pln-meta{display:block;font-size:12px;color:var(--ww-mid)}
    .pln-pri{font-size:12px;margin:0 4px}
    .ww-btn{min-height:28px;padding:2px 8px;font-size:13px;margin-top:4px}
  `],
  template: `
    <a class="ww-rec" [routerLink]="['/work-orders', card().workOrderId]">{{ card().number }}</a>
    <span class="pln-pri"> {{ card().priorityLabel ?? card().priority ?? '' }}</span>
    @if (card().safety) { <span class="ww-chip ww-chip--danger">{{ b.safety }}</span> }
    @if (card().breakIn) { <span class="ww-chip ww-chip--warning">{{ b.breakIn }}</span> }
    @if (card().leaveOverlap) { <span class="ww-chip ww-chip--warning">{{ b.onLeave }}</span> }
    @if (card().frozen) { <span class="ww-chip ww-chip--info"><svg class="ww-ico" aria-hidden="true" focusable="false"><use href="#i-lock"></use></svg> {{ c.frozen }}</span> }
    <span class="pln-title"> {{ card().title }}</span>
    <span class="pln-meta">@if (timeText()) { {{ timeText() }} }
      @if (card().noEstimate) { <span class="pln-noest">{{ b.noEstimate }}</span> } @else if (card().estimatedHours) { {{ hours() }} }</span>
    @if (card().hardMaxLocalDate) { <span class="ww-chip ww-chip--info" [title]="hardMaxTitle()">{{ hardMaxText() }}</span> }
    @if (card().readiness) { <span class="ww-chip ww-chip--neutral">{{ readinessText() }}</span> }
    <button type="button" class="ww-btn ww-btn-sm" [disabled]="!usable()" [attr.aria-describedby]="canMove() ? null : reasonId()" [attr.title]="usable() ? null : whyText()"
      (click)="open.emit()">{{ b.scheduleTo }}</button>
  `,
})
export class PlnCard {
  readonly b = pl6.board;
  readonly c = pl6.common;
  readonly card = input.required<BoardCard>();
  readonly zone = input('UTC');
  readonly canMove = input(false);
  readonly reasonId = input('');
  readonly open = output<void>();
  readonly usable = computed(() => this.canMove() && this.card().draggable !== false && !TERMINAL.includes(this.card().status ?? ''));
  readonly timeText = computed(() => (this.card().start ? localTimeOf(this.card().start!, this.zone()) : ''));
  readonly hours = computed(() => fmt(pl6.common.hours, { n: hoursText(this.card().estimatedHours) }));
  readonly hardMaxText = computed(() => fmt(this.b.hardMax, { date: this.card().hardMaxLocalDate ?? '' }));
  readonly hardMaxTitle = computed(() => fmt(this.b.hardMaxTitle, { date: this.card().hardMaxLocalDate ?? '', zone: this.zone(), source: this.card().hardMaxSource ?? '' }));
  readonly readinessText = computed(() => this.b.readiness[this.card().readiness ?? ''] ?? this.card().readiness ?? '');
  whyText = () => (this.canMove() ? pl6.dialog.notSchedulable : pl6.dialog.readOnlyWhy);

  key(e: KeyboardEvent): void {
    if (e.key !== 'Enter') return;
    const t = e.target as HTMLElement | null;
    if (t && t !== e.currentTarget && t.closest('a, button, input, select, textarea')) return;
    e.preventDefault();
    if (this.usable()) this.open.emit();
  }
}

interface CellTarget { row: BoardRow; col: string }

/**
 * scr-pln-board (/scheduling/board; PLN-01, PLN-03 strip, PLN-04 badge; spec 7.4, K103, K107, K108): ONE standalone Signals component on a CSS
 * grid. Rows are people, crews or locations; columns are the days of the week or month, or the hours of a day; every card sits in the column
 * of its site-local start date (DST weeks included). Each cell carries the capacity strip (numbers and a CSS bar; "n unestimated"; "Capacity
 * not set"). The unscheduled tray lists the site's unscheduled orders. A drag (@angular/cdk/drag-drop, imported only in this lazy chunk) calls
 * the same schedule command as the dialog, after the live preview: when a guard needs a confirmation or a reason, the Schedule-to dialog opens
 * prefilled with the slot instead. Keyboard: arrow keys move between cells, Enter on a card opens the dialog. Without scheduling.move nothing
 * drags and "Schedule to..." is disabled with the reason. Below 760 px the grid becomes a per-day list (drag off, the action on).
 */
@Component({
  selector: 'ww-pln-board',
  imports: [RouterLink, CdkDrag, CdkDropList, CdkDropListGroup, StateBanner, PlnCard, PlnSchedule],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { '(window:resize)': 'onResize()' },
  styles: [`
    :host{display:block}
    .pln-wrap{display:grid;grid-template-columns:minmax(0,1fr) 260px;gap:var(--ww-s3);align-items:start}
    .pln-board{display:grid;border:1px solid var(--ww-border);border-radius:var(--ww-r2);overflow-x:auto;background:var(--ww-surface)}
    .pln-r{display:contents}
    .pln-board .pln-h,.pln-board .pln-who,.pln-board .pln-cell{border-right:1px solid var(--ww-border);border-bottom:1px solid var(--ww-border);padding:6px;min-height:44px;font-size:14px;min-width:0}
    .pln-board .pln-h{background:var(--ww-tint);font-weight:700;position:sticky;top:0;z-index:1}
    .pln-board .pln-who{font-weight:700}
    .pln-cell:focus{outline:2px solid var(--ww-focus);outline-offset:-2px}
    .pln-cell.cdk-drop-list-receiving,.pln-cell.cdk-drop-list-dragging{background:var(--ww-tint)}
    .pln-cap{display:block;font-size:12px;color:var(--ww-mid)}
    .pln-cap--over{color:var(--ww-chip-warning-fg);font-weight:700}
    .pln-bar{display:block;height:4px;border-radius:2px;background:var(--ww-border);margin-top:4px;overflow:hidden}
    .pln-bar i{display:block;height:100%;background:var(--ww-brand-strong)}
    .pln-bar i.pln-over{background:var(--ww-warning)}
    .pln-tray{border:1px solid var(--ww-border);border-radius:var(--ww-r2);padding:var(--ww-s3);background:var(--ww-surface);min-width:0}
    .pln-tray h2{margin-top:0;font-size:1rem}
    .pln-traylist{min-height:44px}
    .pln-day{margin-bottom:var(--ww-s4)}
    .pln-day h2{font-size:1rem}
    .pln-day h3{font-size:.95rem;margin:var(--ww-s2) 0}
    .pln-frozen-word{display:inline-flex;align-items:center;gap:4px}
    @media (max-width:759px){.pln-wrap{grid-template-columns:minmax(0,1fr)}}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ b.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ b.title }}</h1><p class="ww-sub">{{ introText() }}</p></div></div>
    <form class="ww-filters" role="search" [attr.aria-label]="b.viewForm" (submit)="$event.preventDefault()">
      <div class="ww-seg" role="group" [attr.aria-label]="b.range">
        @for (v of views; track v) { <label><input type="radio" name="pb-range" [value]="v" [checked]="view() === v" (change)="setView(v)" />{{ b[v] }}</label> }
      </div>
      <div class="ww-seg" role="group" [attr.aria-label]="b.rowsLegend">
        @for (r of rowModes; track r) { <label><input type="radio" name="pb-rows" [value]="r" [checked]="rowsMode() === r" (change)="setRows(r)" />{{ b[r] }}</label> }
      </div>
      <div class="ww-field"><label for="pb-site">{{ c.site }} <span class="ww-req">{{ c.req }}</span></label>
        <select class="ww-select" id="pb-site" (change)="pickSite($any($event.target).value)">
          @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="x.id === siteId()">{{ x.name }} ({{ x.timeZone }})</option> }
        </select></div>
      <div class="ww-field"><label for="pb-date">{{ dateLabel() }} <span class="ww-req">{{ c.req }}</span></label>
        <input class="ww-input" id="pb-date" type="date" [value]="date()" (change)="setDate($any($event.target).value)"
          (keydown.enter)="$event.preventDefault(); setDate($any($event.target).value)" aria-describedby="pb-date-h" />
        <span class="ww-hint" id="pb-date-h">{{ zoneHint() }}</span></div>
      <button class="ww-btn" type="button" (click)="step(-1)">{{ b.previous[view()] }}</button>
      <button class="ww-btn" type="button" (click)="goToday()">{{ b.today }}</button>
      <button class="ww-btn" type="button" (click)="step(1)">{{ b.next[view()] }}</button>
    </form>
    @if (loadError(); as e) {
      @if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ b.deniedTitle }}</h2><p>{{ b.deniedBody }}</p></div></div>
      } @else { <ww-state [error]="e" [what]="b.what" (retry)="load()" /> }
    } @else if (noSites()) {
      <div class="ww-empty"><h2>{{ c.noSites }}</h2></div>
    } @else if (board(); as bd) {
      @if (!canMove) {
        <div class="ww-banner ww-banner--info" role="status" id="pb-ro"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
          <div><h2>{{ c.readOnly }}</h2><p>{{ b.readOnlyBody }}</p></div></div>
      }
      @if (bd.freeze?.state === 'frozen') {
        <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
          <div><h2><span class="ww-status ww-status--info pln-frozen-word"><svg class="ww-ico" aria-hidden="true" focusable="false"><use href="#i-lock"></use></svg> {{ c.frozen }}</span>
            {{ frozenTitle(bd) }}</h2><p>{{ frozenBody(bd) }}</p>
            <div class="ww-actions"><a class="ww-btn" routerLink="/scheduling/freeze">{{ b.openFreeze }}</a></div></div></div>
      }
      @if (conflict(); as cf) {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ c.conflictTitle }}</h2><p>{{ cf }} {{ c.conflictBody }}</p></div></div>
      }
      @if (failure(); as f) {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ b.failed }}</h2><p>{{ f }}</p></div></div>
      }
      <p class="ww-hint">{{ b.hint }}</p>
      <div class="pln-wrap" cdkDropListGroup>
        <div class="pln-main">
          @if (!rows().length) {
            <div class="ww-empty"><h2>{{ b.noRows }}</h2></div>
          } @else if (!narrow()) {
            <div class="pln-board" #grid role="grid" [attr.aria-label]="gridLabel(bd)" [style.grid-template-columns]="columnsCss(bd)" (keydown)="gridKey($event)">
              <div role="row" class="pln-r">
                <div role="columnheader" class="pln-h"> {{ rowHead() }}</div>
                @for (col of bd.columns; track col) { <div role="columnheader" class="pln-h"> {{ colLabel(col) }}</div> }
              </div>
              @for (row of rows(); track row.key; let r = $index) {
                <div role="row" class="pln-r">
                  <div role="rowheader" class="pln-who"> {{ row.label }}@if (row.qualifications?.length) { <span class="pln-cap"> {{ row.qualifications!.join(', ') }}</span> }</div>
                  @for (col of bd.columns; track col; let ci = $index) {
                    <div role="gridcell" class="pln-cell" [attr.data-r]="r" [attr.data-c]="ci" [attr.data-date]="cellDate(bd, col)" [attr.aria-label]="cellLabel(row, col)"
                      [attr.tabindex]="r === focusR() && ci === focusC() ? 0 : -1" (focusin)="focusCell(r, ci, $event)"
                      cdkDropList [cdkDropListData]="target(row, col)" cdkDropListSortingDisabled (cdkDropListDropped)="dropped($event)"
                      (dragover)="nativeOver($event)" (drop)="nativeDrop($event, row, col)">
                      @for (card of cardsAt(bd, row, col); track card.workOrderId) {
                        <ww-pln-card cdkDrag [cdkDragData]="card" [cdkDragDisabled]="!canDrag(card)" [card]="card" [zone]="bd.siteTzId" [canMove]="canMove" reasonId="pb-ro"
                          (open)="openDialog(card)" (dragstart)="hold(card)" (dragend)="clearHeld()" />
                      }
                      @if (capAt(row, col, ci); as cp) {
                        @if (cp.capacityNotSet) { <span class="pln-cap"> {{ b.capacityNotSet }}</span> }
                        @else {
                          <span class="pln-bar" aria-hidden="true"><i [style.width.%]="pct(cp)" [class.pln-over]="over(cp)"></i></span>
                          <span class="pln-cap" [class.pln-cap--over]="over(cp)"> {{ capText(cp) }}</span>
                        }
                        @if (cp.unestimated) { <span class="pln-cap"> {{ unestText(cp) }}</span> }
                      }
                    </div>
                  }
                </div>
              }
            </div>
            <p class="ww-muted">{{ b.zoneNote }}</p>
            @if (bd.capacityByCraft?.length) { <p class="ww-hint">{{ craftLine(bd) }}</p> }
            @if (bd.rowsCapped) { <p class="ww-hint">{{ cappedText(bd) }}</p> }
          } @else {
            @for (day of days(bd); track day) {
              <section class="pln-day" [attr.aria-labelledby]="'pd-' + day">
                <h2 [id]="'pd-' + day">{{ dayHeading(day, bd) }}</h2>
                @let hasAny = dayHasCards(bd, day);
                @for (row of rows(); track row.key) {
                  @let list = cardsOnDay(bd, row, day);
                  @if (list.length) {
                    <div class="ww-card"><h3>{{ row.label }}@if (dayCap(row, day); as cp) { <span class="pln-cap"> {{ cp.capacityNotSet ? b.capacityNotSet : capText(cp) }}</span> }</h3>
                      @for (card of list; track card.workOrderId) { <ww-pln-card [card]="card" [zone]="bd.siteTzId" [canMove]="canMove" reasonId="pb-ro" (open)="openDialog(card)" /> }
                    </div>
                  }
                }
                @if (!hasAny) { <p class="ww-muted">{{ b.noCardsDay }}</p> }
              </section>
            }
          }
        </div>
        <aside class="pln-tray" aria-labelledby="pb-tray-h">
          <h2 id="pb-tray-h">{{ trayHeading(bd) }}</h2>
          <div class="ww-field"><label for="pb-tray-q">{{ b.traySearch }}</label>
            <input class="ww-input" id="pb-tray-q" type="search" [value]="trayQuery()" (input)="trayQuery.set($any($event.target).value)" /></div>
          @if (narrow()) {
            <div class="pln-traylist">
              @for (card of trayCards(bd); track card.workOrderId) { <ww-pln-card [card]="card" [zone]="bd.siteTzId" [canMove]="canMove" reasonId="pb-ro" (open)="openDialog(card)" /> }
            </div>
          } @else {
            <div class="pln-traylist" cdkDropList [cdkDropListData]="null" [cdkDropListEnterPredicate]="noEnter" cdkDropListSortingDisabled>
              @if (canMove && bd.tray.length) { <p class="ww-hint">{{ b.trayHint }}</p> }
              @for (card of trayCards(bd); track card.workOrderId) {
                <ww-pln-card cdkDrag [cdkDragData]="card" [cdkDragDisabled]="!canDrag(card)" [card]="card" [zone]="bd.siteTzId" [canMove]="canMove" reasonId="pb-ro"
                  (open)="openDialog(card)" (dragstart)="hold(card)" (dragend)="clearHeld()" />
              }
            </div>
          }
          @if (!bd.tray.length) { <p class="ww-muted">{{ b.trayEmpty }}</p> } @else if (!trayCards(bd).length) { <p class="ww-muted">{{ b.trayNoMatch }}</p> }
        </aside>
      </div>
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ b.loading }}</div></div>
    }
    @if (dialog(); as d) {
      <ww-pln-schedule [workOrderId]="d.id" [prefill]="d.prefill" [embedded]="true" (saved)="afterSave($event)" (closed)="dialog.set(null)" />
    }
  `,
})
export class PlnBoard implements OnInit {
  readonly b = pl6.board;
  readonly c = pl6.common;
  readonly views: BoardView[] = ['day', 'week', 'month'];
  readonly rowModes: BoardRows[] = ['people', 'crews', 'locations'];
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly toast = inject(Toast);
  private readonly title = inject(Title);
  private readonly route = inject(ActivatedRoute);
  private readonly grid = viewChild<ElementRef<HTMLElement>>('grid');
  readonly canMove = this.session.can('scheduling.move');

  readonly sites = signal<SiteOption[]>([]);
  readonly siteId = signal('');
  readonly noSites = signal(false);
  readonly view = signal<BoardView>('week');
  readonly rowsMode = signal<BoardRows>('people');
  readonly date = signal('');
  readonly board = signal<BoardResponse | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly conflict = signal<string | null>(null);
  readonly failure = signal<string | null>(null);
  readonly narrow = signal(narrowNow());
  readonly focusR = signal(0);
  readonly focusC = signal(0);
  readonly trayQuery = signal('');
  readonly dialog = signal<{ id: string; prefill: SchedulePrefill | null } | null>(null);
  /** The card of a native HTML5 drag (the cdk drag is the main path; a native drop on a cell takes the same route). */
  held: BoardCard | null = null;
  private seq = 0;
  readonly noEnter = () => false;

  readonly site = computed(() => this.sites().find((x) => x.id === this.siteId()) ?? null);
  readonly zone = computed(() => this.board()?.siteTzId || this.site()?.timeZone || 'UTC');
  readonly introText = computed(() => fmt(this.b.intro, { site: this.site()?.name ?? '', zone: this.zone() }));
  readonly zoneHint = computed(() => fmt(this.c.zoneHint, { zone: this.zone() }));
  readonly dateLabel = computed(() => (this.view() === 'week' ? this.b.weekStarting : this.view() === 'month' ? this.b.monthOf : this.b.date));
  readonly rowHead = computed(() => fmt(this.b.rowHead, { rows: this.b.rowsWord[this.rowsMode()] }));
  /** The rows of the answer, plus "Unassigned" when a scheduled card belongs to no row. */
  readonly rows = computed<BoardRow[]>(() => {
    const bd = this.board();
    if (!bd) return [];
    const keys = new Set(bd.rows.map((r) => r.key));
    const orphan = bd.cards.some((c) => !keys.has(c.rowKey ?? ''));
    return orphan ? [...bd.rows, { key: '', label: this.b.unassigned, kind: 'unassigned', capacity: null, qualifications: null }] : bd.rows;
  });

  ngOnInit(): void {
    this.title.setTitle(this.b.pageTitle);
    const q = this.route.snapshot.queryParamMap;
    const v = q.get('view');
    if (v === 'day' || v === 'week' || v === 'month') this.view.set(v);
    const r = q.get('rows');
    if (r === 'people' || r === 'crews' || r === 'locations') this.rowsMode.set(r);
    const d = q.get('date');
    if (d && isDateColumn(d)) this.date.set(d);
    void this.init(q.get('siteId'));
  }

  private async init(wanted: string | null): Promise<void> {
    const list = sitesOf(await this.api.get<unknown>('/sites').catch(() => []), this.session.me()?.sites ?? []);
    this.sites.set(list);
    const pick = wanted && list.some((x) => x.id === wanted) ? wanted : list.some((x) => x.id === this.session.siteId()) ? this.session.siteId() : (list[0]?.id ?? '');
    this.siteId.set(pick);
    if (!pick) {
      this.noSites.set(true);
      return;
    }
    if (!this.date()) this.date.set(todayIn(this.site()?.timeZone || 'UTC'));
    await this.load();
  }

  async load(): Promise<void> {
    if (!this.siteId()) return;
    const n = ++this.seq;
    this.loadError.set(null);
    try {
      const bd = await this.api.get<BoardResponse>('/scheduling/board', { view: this.view(), date: this.date(), rows: this.rowsMode(), siteId: this.siteId() });
      if (n !== this.seq) return;
      this.board.set({ ...bd, columns: bd.columns ?? [], rows: bd.rows ?? [], cards: bd.cards ?? [], tray: bd.tray ?? [] });
      this.focusR.set(Math.min(this.focusR(), Math.max(0, (bd.rows?.length ?? 1) - 1)));
      this.focusC.set(Math.min(this.focusC(), Math.max(0, (bd.columns?.length ?? 1) - 1)));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (n === this.seq) this.loadError.set(x);
    }
  }

  setView(v: BoardView): void {
    if (v === this.view()) return;
    this.view.set(v);
    void this.load();
  }

  setRows(r: BoardRows): void {
    if (r === this.rowsMode()) return;
    this.rowsMode.set(r);
    void this.load();
  }

  pickSite(id: string): void {
    if (id === this.siteId()) return;
    this.siteId.set(id);
    this.board.set(null);
    void this.load();
  }

  setDate(value: string): void {
    if (!isDateColumn(value) || value === this.date()) return;
    this.date.set(value);
    void this.load();
  }

  goToday(): void {
    this.setDate(todayIn(this.zone()));
  }

  step(n: number): void {
    const d = this.date() || todayIn(this.zone());
    if (this.view() === 'month') {
      const [y, m] = d.split('-').map(Number);
      const next = new Date(Date.UTC(y, m - 1 + n, 1)).toISOString().slice(0, 10);
      this.setDate(next);
    } else this.setDate(addDays(d, this.view() === 'week' ? 7 * n : n));
  }

  onResize(): void {
    const now = narrowNow();
    if (now !== this.narrow()) this.narrow.set(now);
  }

  // ------------------------------------------------------------------------------------------------ layout

  columnsCss(bd: BoardResponse): string {
    return `170px repeat(${Math.max(1, bd.columns.length)}, minmax(${this.view() === 'month' ? 96 : 128}px, 1fr))`;
  }

  colLabel(col: string): string {
    if (!isDateColumn(col)) return hourOf(col);
    return `${this.b.weekdaysShort[weekdayIndex(col)]} ${col.slice(5)}`;
  }

  cellDate(bd: BoardResponse, col: string): string {
    return isDateColumn(col) ? col : (bd.date ?? this.date());
  }

  cellLabel(row: BoardRow, col: string): string {
    return fmt(this.b.cell, { row: row.label, column: isDateColumn(col) ? `${this.colLabel(col).split(' ')[0]} ${col}` : `${this.date()} ${hourOf(col)}` });
  }

  gridLabel(bd: BoardResponse): string {
    return fmt(this.b.gridLabel, { view: this.b[this.view()].toLowerCase(), date: bd.date ?? this.date(), zone: bd.siteTzId });
  }

  target(row: BoardRow, col: string): CellTarget {
    return { row, col };
  }

  private columnOf(bd: BoardResponse, card: BoardCard): string | null {
    if (!card.start) return null;
    const zone = bd.siteTzId || 'UTC';
    if (this.view() === 'day' || !bd.columns.some(isDateColumn)) {
      const hour = localTimeOf(card.start, zone).slice(0, 2);
      return bd.columns.find((c) => !isDateColumn(c) && hourOf(c).slice(0, 2) === hour) ?? null;
    }
    const day = localDateOf(card.start, zone);
    return bd.columns.includes(day) ? day : null;
  }

  cardsAt(bd: BoardResponse, row: BoardRow, col: string): BoardCard[] {
    return bd.cards.filter((c) => (c.rowKey ?? '') === row.key && this.columnOf(bd, c) === col);
  }

  capAt(row: BoardRow, col: string, index: number): BoardCapacity | null {
    const list = row.capacity ?? [];
    return list.find((x) => x.column === col) ?? list[index] ?? null;
  }

  pct(cp: BoardCapacity): number {
    if (!cp.availableHours) return cp.scheduledHours ? 100 : 0;
    return Math.min(100, Math.round((cp.scheduledHours / cp.availableHours) * 100));
  }

  over(cp: BoardCapacity): boolean {
    return !cp.capacityNotSet && cp.scheduledHours > cp.availableHours;
  }

  capText(cp: BoardCapacity): string {
    return fmt(this.b.capacity, { scheduled: hoursText(cp.scheduledHours), available: hoursText(cp.availableHours) });
  }

  unestText(cp: BoardCapacity): string {
    return fmt(this.b.unestimated, { n: cp.unestimated });
  }

  days(bd: BoardResponse): string[] {
    const dates = bd.columns.filter(isDateColumn);
    return dates.length ? dates : [bd.date ?? this.date()];
  }

  dayHeading(day: string, bd: BoardResponse): string {
    return fmt(this.b.dayList, { day: `${this.b.weekdaysShort[weekdayIndex(day)]} ${day}`, zone: bd.siteTzId });
  }

  cardsOnDay(bd: BoardResponse, row: BoardRow, day: string): BoardCard[] {
    return bd.cards.filter((c) => (c.rowKey ?? '') === row.key && !!c.start && localDateOf(c.start, bd.siteTzId || 'UTC') === day);
  }

  dayHasCards(bd: BoardResponse, day: string): boolean {
    return bd.cards.some((c) => !!c.start && localDateOf(c.start, bd.siteTzId || 'UTC') === day);
  }

  dayCap(row: BoardRow, day: string): BoardCapacity | null {
    return (row.capacity ?? []).find((x) => x.column === day) ?? null;
  }

  trayCards(bd: BoardResponse): BoardCard[] {
    const q = this.trayQuery().trim().toLowerCase();
    return q ? bd.tray.filter((c) => `${c.number} ${c.title}`.toLowerCase().includes(q)) : bd.tray;
  }

  /** Run 4 R6b (K128): the range's capacity by craft on one line. */
  craftLine(bd: BoardResponse): string {
    const parts = (bd.capacityByCraft ?? []).map((c) => {
      const cells = Array.isArray(c.capacity) ? c.capacity : [];
      const sum = (k: 'availableHours' | 'scheduledHours') => cells.reduce((t, x) => t + Number(x[k] ?? 0), 0);
      return fmt(pl7.board.craftLine, { craft: c.craft, people: c.people ?? 0, scheduled: hoursText(sum('scheduledHours')), available: hoursText(Array.isArray(c.capacity) ? sum('availableHours') : Number(c.capacity ?? c.hours ?? 0)) });
    });
    return `${pl7.board.capacityByCraft} ${parts.join(', ')}`;
  }

  cappedText(bd: BoardResponse): string {
    return fmt(this.b.capped, { n: bd.maxRows ?? bd.rows.length });
  }

  trayHeading(bd: BoardResponse): string {
    return fmt(this.b.trayCount, { n: bd.tray.length });
  }

  frozenTitle(bd: BoardResponse): string {
    return fmt(this.b.frozenTitle, { date: bd.freeze?.weekStart ?? '', zone: bd.siteTzId });
  }

  frozenBody(bd: BoardResponse): string {
    return bd.freeze?.frozenByName ? fmt(this.b.frozenBody, { name: bd.freeze.frozenByName }) : this.b.frozenBodyNoName;
  }

  canDrag(card: BoardCard): boolean {
    return this.canMove && !this.narrow() && card.draggable !== false && !TERMINAL.includes(card.status ?? '');
  }

  // ------------------------------------------------------------------------------------------------ keyboard

  focusCell(r: number, c: number, e: FocusEvent): void {
    if ((e.target as HTMLElement | null)?.getAttribute('role') !== 'gridcell') return;
    this.focusR.set(r);
    this.focusC.set(c);
  }

  gridKey(e: KeyboardEvent): void {
    const moves: Record<string, [number, number]> = { ArrowRight: [0, 1], ArrowLeft: [0, -1], ArrowDown: [1, 0], ArrowUp: [-1, 0] };
    const m = moves[e.key];
    if (!m) return;
    const cell = (e.target as HTMLElement | null)?.closest('[role="gridcell"]') as HTMLElement | null;
    const host = this.grid()?.nativeElement;
    if (!cell || !host) return;
    const r = Number(cell.dataset['r']) + m[0];
    const c = Number(cell.dataset['c']) + m[1];
    const next = host.querySelector(`[role="gridcell"][data-r="${r}"][data-c="${c}"]`) as HTMLElement | null;
    if (!next) return;
    e.preventDefault();
    this.focusR.set(r);
    this.focusC.set(c);
    next.setAttribute('tabindex', '0');
    cell.setAttribute('tabindex', '-1');
    next.focus();
  }

  // ------------------------------------------------------------------------------------------------ moves

  openDialog(card: BoardCard, prefill: SchedulePrefill | null = null): void {
    if (!this.canMove || this.dialog()) return;
    this.failure.set(null);
    this.conflict.set(null);
    this.dialog.set({ id: card.workOrderId, prefill });
  }

  afterSave(message: string): void {
    this.dialog.set(null);
    this.toast.show(message);
    void this.load();
  }

  dropped(e: CdkDragDrop<CellTarget>): void {
    const t = e.container.data;
    if (!t || e.container === e.previousContainer) return;
    void this.dropOn(e.item.data as BoardCard, t.row, t.col);
  }

  nativeOver(e: DragEvent): void {
    if (this.held) e.preventDefault();
  }

  nativeDrop(e: DragEvent, row: BoardRow, col: string): void {
    const card = this.held;
    this.held = null;
    if (!card) return;
    e.preventDefault();
    void this.dropOn(card, row, col);
  }

  hold(card: BoardCard): void {
    this.held = card;
  }

  clearHeld(): void {
    setTimeout(() => (this.held = null));
  }

  /**
   * A drop: the slot is the cell's person or crew, its local date and (week, month) the card's own local time or (day) the column's hour. The
   * live preview decides: no confirmation or reason needed, the schedule command runs with moveKind drag; otherwise the dialog opens prefilled.
   */
  async dropOn(card: BoardCard, row: BoardRow, col: string): Promise<void> {
    const bd = this.board();
    if (!bd || !this.canDrag(card) || this.dialog()) return;
    const zone = bd.siteTzId || 'UTC';
    const date = isDateColumn(col) ? col : (bd.date ?? this.date());
    // a drop in a week or month column keeps the card's own local start time; an unscheduled card lands at the rule's default drop time
    // (scheduling.board default_drop_local_time, given by the board answer, K125); without one the dialog asks for the time
    const dropTime = /^\d{2}:\d{2}/.test(bd.defaultDropLocalTime ?? '') ? bd.defaultDropLocalTime!.slice(0, 5) : '';
    const time = isDateColumn(col) ? (card.start ? localTimeOf(card.start, zone) : dropTime) : hourOf(col);
    const pre: SchedulePrefill = { date, time: time || null, moveKind: 'drag' };
    if (row.kind === 'crew' || (this.rowsMode() === 'crews' && row.kind !== 'unassigned')) pre.assigneeTeamId = row.key || null;
    else if (row.kind === 'location' || (this.rowsMode() === 'locations' && row.kind !== 'unassigned')) {
      this.openDialog(card, pre); // a location row names no person: the dialog asks for one
      return;
    } else pre.assigneeUserId = row.key || null;
    if (!time) {
      this.openDialog(card, pre);
      return;
    }
    if (card.start && (card.rowKey ?? '') === row.key && localDateOf(card.start, zone) === date && localTimeOf(card.start, zone) === time) return;
    const start = instantOf(date, time, zone);
    if (!start) return;
    const path = `/scheduling/work-orders/${card.workOrderId}`;
    this.failure.set(null);
    this.conflict.set(null);
    try {
      const p = await this.api.get<SchedulePreview>(`${path}/schedule-preview`, {
        start, assignee: pre.assigneeUserId ?? pre.assigneeTeamId ?? null, duration: card.estimatedHours ?? null,
      });
      const ask = !!p.blocked || !!p.laterThanOriginal || (p.guards ?? []).some((g) => g.blocking || g.requiresConfirm || g.requiresReason);
      if (ask) {
        this.openDialog(card, pre);
        return;
      }
      await this.api.post<unknown>(`${path}/schedule`, {
        clientOperationId: uuidv7(), assigneeUserId: pre.assigneeUserId ?? null, assigneeTeamId: pre.assigneeTeamId ?? null, start, durationHours: null,
        reasonCode: null, reasonText: null, confirm: [], notifyAssignee: true, rowVersion: card.rowVersion, moveKind: 'drag',
      });
      const name = row.kind === 'unassigned' ? '' : row.label;
      this.toast.show(name ? fmt(this.b.movedTo, { number: card.number, name, date: `${date} ${time}`, zone }) : fmt(this.b.moved, { number: card.number, date: `${date} ${time}`, zone }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const body = problemBody(x);
      if (x.status === 412) {
        const who = typeof body['changedByName'] === 'string' ? (body['changedByName'] as string) : '';
        this.conflict.set(who ? fmt(this.c.changedBy, { name: who }) : this.c.conflictNoName);
        await this.load();
      } else if (x.status === 409 || x.status === 422) this.openDialog(card, pre);
      else this.failure.set(x.problem?.detail || (typeof body['detail'] === 'string' ? (body['detail'] as string) : '') || this.b.failed);
    }
  }
}
