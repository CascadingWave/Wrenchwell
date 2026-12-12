import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { WoDialog } from '../work-orders/dialog';
import { INVENTORY_FORMS, LocationView, OpAttempt, fieldErrors, itemsOf, messageOf } from './parts-models';
import { CountListRow, exportHref } from './parts-r4-models';
import { p4 } from './parts-r4-strings';

const STATES = ['planned', 'in_progress', 'submitted', 'approved', 'rejected', 'posted', 'cancelled'];

/**
 * scr-cnt-list (/parts/counts; INV-28): the count sheets of the caller's sites with the state and storeroom filters. "Plan a count" opens the
 * wizard (step 1 plans a tier or ad hoc sheet); a Planned or In progress sheet is resumed in the wizard; a
 * Submitted or later sheet opens its review; Cancel asks a reason (cnt-cancel). Export CSV with inventory.export. Writes carry
 * X-Client-Operation-Id; the server checks inventory.count at the storeroom's site.
 */
@Component({
  selector: 'ww-cnt-list',
  imports: [RouterLink, StateBanner, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true,
  styles: [`
    .c-filter{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end;margin-bottom:var(--ww-s3)}
    .c-filter .ww-field{flex:0 1 220px;min-width:0;margin:0}.c-filter .ww-select{width:100%;box-sizing:border-box}
    .c-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-start}
    .c-why{font-size:13px;color:var(--ww-mid);margin:4px 0 0;max-width:320px}
    .c-dlg{min-width:0;max-width:100%}.c-dlg .ww-input,.c-dlg .ww-select,.c-dlg .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}
    td{overflow-wrap:anywhere}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/parts">{{ c.parts }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="c-acts">
        <div>@if (canCount) { <a class="ww-btn ww-btn--primary" routerLink="/parts/counts/new/step/1">{{ s.newSheet }}</a> }
          @else { <button type="button" class="ww-btn ww-btn--primary" disabled aria-describedby="cnt-why">{{ s.newSheet }}</button><p class="c-why" id="cnt-why">{{ s.countWhy }}</p> }</div>
        @if (canExport) { <div><a class="ww-btn" [href]="exportUrl()" download>{{ c.exportCsv }}</a></div> }
      </div>
    </div>
    <form class="c-filter" role="search" [attr.aria-label]="s.filterForm" (submit)="$event.preventDefault(); load()">
      <div class="ww-field"><label for="cnt-state">{{ s.state }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="cnt-state" name="state" (change)="state.set($any($event.target).value); load()">
          <option value="" [selected]="!state()">{{ c.all }}</option>
          @for (k of states; track k) { <option [value]="k" [selected]="state() === k">{{ st[k] }}</option> }</select></div>
      <div class="ww-field"><label for="cnt-room">{{ s.storeroom }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="cnt-room" name="storeroomId" (change)="room.set($any($event.target).value); load()">
          <option value="" [selected]="!room()">{{ s.allStorerooms }}</option>
          @for (r of rooms(); track r.id) { <option [value]="r.id" [selected]="room() === r.id">{{ r.code }}{{ r.name ? ' ' + r.name : '' }}</option> }</select></div>
    </form>
    @if (note(); as n) { <p [class]="n.error ? 'ww-error' : 'ww-hint'" [attr.role]="n.error ? 'alert' : 'status'">{{ n.text }}</p> }
    @if (loadError(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (rows(); as list) {
      @if (list.length) {
        <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.number }}</th><th scope="col">{{ s.tier }}</th><th scope="col">{{ s.storeroom }}</th><th scope="col" class="ww-r">{{ s.lines }}</th>
            <th scope="col">{{ s.state }}</th><th scope="col">{{ s.scheduled }}</th><th scope="col">{{ s.counter }}</th><th scope="col">{{ s.actions }}</th></tr></thead>
          <tbody>@for (x of list; track x.id) {
            <tr><td class="ww-mono">{{ x.number }}</td><td>{{ tierWord(x.tier) }}@if (x.blind) { <span class="ww-chip ww-chip--neutral">{{ s.blind }}</span> }</td>
              <td class="ww-mono">{{ x.storeroomCode }}</td><td class="ww-r">{{ x.lineCount }}</td><td>{{ st[x.state] ?? x.state }}</td>
              <td>{{ x.scheduledDate }}</td><td>{{ fmtText(s.countedOf, { done: x.countedLines, total: x.lineCount }) }}</td>
              <td><div class="c-acts">
                @if (canCount && (x.state === 'planned' || x.state === 'in_progress')) {
                  <a class="ww-btn ww-btn-sm" routerLink="/parts/counts/new/step/2" [queryParams]="{ sheet: x.id }" [attr.aria-label]="fmtText(s.resumeName, { number: x.number })">{{ s.resume }}</a>
                }
                @if (x.state !== 'planned' && x.state !== 'in_progress' && x.state !== 'cancelled') {
                  <a class="ww-btn ww-btn-sm" [routerLink]="['/parts/counts', x.id, 'review']" [attr.aria-label]="fmtText(s.reviewName, { number: x.number })">{{ s.review }}</a>
                }
                @if (canCount && (x.state === 'planned' || x.state === 'in_progress' || x.state === 'submitted')) {
                  <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="fmtText(s.cancelName, { number: x.number })" (click)="openCancel(x)">{{ s.cancel }}</button>
                }
              </div></td></tr>
          }</tbody></table></div>
      } @else if (state() || room()) { <div class="ww-empty"><h2>{{ s.noMatch }}</h2></div> }
      @else { <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div> }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }

    @if (cancelling(); as x) {
      <ww-wo-dialog [heading]="fmtText(s.cancelTitle, { number: x.number })" (dismissed)="dismiss(f.countCancel)">
        <form class="ww-form c-dlg" [attr.data-ww-form]="f.countCancel" (submit)="$event.preventDefault(); cancel(x)" novalidate>
          @if (dlgError(); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
          <div class="ww-field" [class.is-invalid]="!!errs()['reason']"><label for="cc-reason">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-textarea" id="cc-reason" name="reason" rows="3" maxlength="500" [value]="v()['reason'] ?? ''" (input)="setV('reason', $any($event.target).value)"
              [attr.aria-invalid]="errs()['reason'] ? 'true' : null" [attr.aria-describedby]="errs()['reason'] ? 'cc-reason-e' : null"></textarea>
            @if (errs()['reason']) { <span class="ww-error" id="cc-reason-e">{{ errs()['reason'] }}</span> }</div>
          <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.countCancel)">{{ s.keep }}</button>
            <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ s.cancelSave }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class CntList implements OnInit {
  readonly s = p4.counts;
  readonly c = p4.common;
  readonly st = p4.countStates;
  readonly states = STATES;
  readonly f = INVENTORY_FORMS;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly toast = inject(Toast);
  private readonly dirty = inject(DirtyTracker);
  private readonly title = inject(Title);
  private readonly session = inject(Session);
  readonly canCount = this.session.can('inventory.count');
  readonly canExport = this.session.can('inventory.export');
  private readonly attempt = new OpAttempt();

  readonly state = signal('');
  readonly room = signal('');
  readonly rooms = signal<LocationView[]>([]);
  readonly rows = signal<CountListRow[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly note = signal<{ text: string; error: boolean } | null>(null);
  readonly cancelling = signal<CountListRow | null>(null);
  readonly busy = signal(false);
  readonly dlgError = signal<string | null>(null);
  readonly errs = signal<Record<string, string>>({});
  readonly v = signal<Record<string, string>>({});

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.api.get<unknown>('/inventory/locations', { kind: 'storeroom' }).then((b) => this.rooms.set(itemsOf<LocationView>(b).filter((r) => r.kind === 'storeroom' && r.status === 'active')), () => undefined);
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.rows.set(null);
    try {
      this.rows.set(itemsOf<CountListRow>(await this.api.get<unknown>('/inventory/counts', { state: this.state() || null, storeroomId: this.room() || null })));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  exportUrl = () => exportHref('/inventory/counts/export.csv', { state: this.state(), storeroomId: this.room() });
  setV(k: string, value: string): void {
    this.v.set({ ...this.v(), [k]: value });
  }

  openCancel(x: CountListRow): void {
    this.errs.set({});
    this.dlgError.set(null);
    this.v.set({});
    this.cancelling.set(x);
  }

  dismiss(key: string): void {
    this.dirty.clear(key);
    this.cancelling.set(null);
  }

  private async write(key: string, url: string, body: unknown, done: (res: unknown) => string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.dlgError.set(null);
    try {
      const res = await this.op.post<unknown>(url, body, this.attempt.op({ url, body }));
      this.attempt.done();
      this.dirty.clear(key);
        this.cancelling.set(null);
      const t = done(res);
      this.toast.show(t);
      this.note.set({ text: t, error: false });
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x);
      if (Object.keys(fe).length) this.errs.set(fe);
      this.dlgError.set(messageOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  async cancel(x: CountListRow): Promise<void> {
    const reason = (this.v()['reason'] ?? '').trim();
    if (reason.length < 3 || reason.length > 500) {
      this.errs.set({ reason: this.c.reasonRequired });
      return;
    }
    await this.write(this.f.countCancel, `/inventory/counts/${x.id}/cancel`, { reason }, () => fmt(this.s.cancelled, { number: x.number }));
  }

  tierWord = (k: string) => p4.tiers[k] ?? k;
  fmtText = (t: string, v: Record<string, string | number | null | undefined>) => fmt(t, v);
}
