import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { prm } from '../../core/strings/prm';
import { StateBanner } from '../../shell/ui';
import { EmptyState } from '../../shell/table/empty-state';
import { StatusBadge, Tone } from '../../shell/table/status-badge';
import { itemsOf } from '../pack-records/pack-models';
import { PermitNav } from './permit-nav';
import { BOARD_STATUSES, PermitBoardResult, PermitBoardRow, PermitTemplateRow, permitSite, zoneOf } from './permit-models';

const TONES: Record<string, Tone> = { pending: 'info', current: 'success', expiring: 'warning', past_end_not_cancelled: 'danger', parent_cancelled_child_open: 'warning' };

/**
 * Run 12 R2d (SAF-53; spec R2 section 6): scr-prm-board (/permits, work_orders.view). The open permits of ONE site (the shell's site or the
 * person's first, D2: never asked without siteId; the API answers a site outside the person's the unknown-permit 404), filtered by status and
 * permit: number (to the detail), permit, subject, supervisor, the end in the site's time with its zone, minutes left (negative = past end),
 * entrants and the board state, including "Past end, not cancelled" (S37). The server orders past end first, then least time left; Show more
 * follows its cursor.
 */
@Component({
  selector: 'ww-permit-board',
  imports: [RouterLink, StateBanner, EmptyState, StatusBadge, PermitNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.pb-filters{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end}.pb-filters > .ww-field{flex:1 1 160px;min-width:0}
    .pb-past{color:var(--ww-chip-danger-fg);font-weight:600}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <a class="ww-btn ww-btn--primary" routerLink="/permits/new">{{ s.newPermit }}</a></div>
    <ww-permit-nav />
    <form role="search" class="ww-form pb-filters" [attr.aria-label]="c.filter" (submit)="$event.preventDefault(); load()" novalidate>
      <div class="ww-field"><label for="pb-site">{{ c.site }}</label>
        <select class="ww-select" id="pb-site" name="siteId" (change)="siteId.set($any($event.target).value); load()">
          @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="siteId() === x.id">{{ x.name }}</option> }
        </select></div>
      <div class="ww-field"><label for="pb-status">{{ c.status }}</label>
        <select class="ww-select" id="pb-status" name="status" (change)="status.set($any($event.target).value); load()">
          <option value="" [selected]="!status()">{{ c.anyStatus }}</option>
          @for (st of statuses; track st) { <option [value]="st" [selected]="status() === st">{{ statusLabel(st) }}</option> }
        </select></div>
      <div class="ww-field"><label for="pb-template">{{ c.template }}</label>
        <select class="ww-select" id="pb-template" name="templateId" (change)="templateId.set($any($event.target).value); load()">
          <option value="" [selected]="!templateId()">{{ c.anyTemplate }}</option>
          @for (t of templates(); track t.id) { <option [value]="t.id" [selected]="templateId() === t.id">{{ t.name }}</option> }
        </select></div>
    </form>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (!siteId()) { <ww-empty-state [title]="s.none" [body]="s.noSite" /> }
      @else if (!list.length) { <ww-empty-state [title]="s.none" [body]="s.noneBody" /> }
      @else {
        <p class="ww-hint">{{ zoneLine() }}</p>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.number }}</th><th scope="col">{{ s.permit }}</th><th scope="col">{{ s.subject }}</th><th scope="col">{{ s.supervisor }}</th>
            <th scope="col">{{ s.ends }}</th><th scope="col">{{ s.left }}</th><th scope="col">{{ s.entrants }}</th><th scope="col">{{ s.state }}</th></tr></thead>
          <tbody>@for (r of list; track r.id) {
            <tr [attr.data-ww-permit]="r.id"><td><a class="ww-rec" [routerLink]="['/permits', r.id]" [attr.aria-label]="openName(r)">{{ r.permitNumber || s.noNumber }}</a></td>
              <td>{{ r.templateName }}</td><td>{{ r.subjectName ?? c.dash }}</td><td>{{ r.supervisorName ?? c.dash }}</td>
              <td>{{ r.expiresAtLocal ?? c.dash }}</td><td [class.pb-past]="(r.minutesLeft ?? 0) < 0">{{ leftText(r) }}</td>
              <td>{{ r.entrantsCount ?? c.dash }}</td><td><ww-status-badge [label]="stateLabel(r.boardState)" [tone]="tone(r.boardState)" /></td></tr>
          }</tbody></table></div>
        @if (cursor()) { <div class="ww-actions"><button type="button" class="ww-btn" [disabled]="busy()" (click)="more()">{{ s.more }}</button></div> }
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class PermitBoardPage implements OnInit {
  readonly s = prm.board;
  readonly c = prm.common;
  readonly statuses = BOARD_STATUSES;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  readonly siteId = signal(permitSite(this.session));
  readonly status = signal('');
  readonly templateId = signal('');
  readonly rows = signal<PermitBoardRow[] | null>(null);
  readonly cursor = signal<string | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly busy = signal(false);
  readonly templates = signal<PermitTemplateRow[]>([]);
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  statusLabel = (st: string) => prm.statuses[st] ?? st;
  stateLabel = (st: string) => prm.states[st] ?? st;
  tone = (st: string): Tone => TONES[st] ?? 'neutral';
  openName = (r: PermitBoardRow) => fmt(this.s.open, { number: r.permitNumber || r.templateName });
  zoneLine = () => fmt(this.c.zoneNote, { zone: zoneOf(this.session, this.siteId()) });
  leftText = (r: PermitBoardRow) =>
    r.minutesLeft === null || r.minutesLeft === undefined ? this.c.dash : r.minutesLeft < 0 ? fmt(this.s.pastBy, { n: -r.minutesLeft }) : fmt(this.s.leftMin, { n: r.minutesLeft });

  ngOnInit(): void {
    this.api.get<unknown>('/checklists/permit-templates').then((b) => this.templates.set(itemsOf<PermitTemplateRow>(b).filter((t) => t.active !== false))).catch(() => undefined);
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.rows.set(null);
    this.cursor.set(null);
    if (!this.siteId()) {
      this.rows.set([]); // no site of the person's own: never asked without one
      return;
    }
    try {
      const page = await this.api.get<PermitBoardResult>('/permits', { siteId: this.siteId(), status: this.status() || null, templateId: this.templateId() || null });
      this.rows.set(itemsOf<PermitBoardRow>(page));
      this.cursor.set(page?.nextCursor ?? null);
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }

  async more(): Promise<void> {
    const cur = this.cursor();
    if (!cur || this.busy()) return;
    this.busy.set(true);
    try {
      const page = await this.api.get<PermitBoardResult>('/permits', { siteId: this.siteId(), status: this.status() || null, templateId: this.templateId() || null, cursor: cur });
      this.rows.set([...(this.rows() ?? []), ...itemsOf<PermitBoardRow>(page)]);
      this.cursor.set(page?.nextCursor ?? null);
    } catch (e) {
      this.error.set(e as ApiError);
    } finally {
      this.busy.set(false);
    }
  }
}
