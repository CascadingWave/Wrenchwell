import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { clkR9 } from '../../core/strings/clocks-r9';
import { DirtyTracker } from '../../shell/dirty';
import { StatusBadge } from '../../shell/table/status-badge';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { WoDialog } from '../work-orders/dialog';
import { CLK_VERSION_DECIDE_FORM } from './form-keys';
import { ClockVersionChange } from './models';

type Decision = { kind: 'approve' | 'reject'; change: ClockVersionChange };

/**
 * scr-clk-version-change-list (/clocks/version-changes; PEN-05; clocks.view): proposals to move a running clock to another version of its
 * template, with the clock, the versions, the due date before and after, whether the change shortens the due date, the state and who
 * proposed it. Approve and Reject (clocks.administer) ask for a note; a shortening change must be accepted explicitly. The proposer never
 * decides their own proposal (PEN-05-AC4): Approve and Reject are disabled for them with the reason.
 */
@Component({
  selector: 'ww-clk-version-changes',
  imports: [RouterLink, StatusBadge, StateBanner, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ s.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (notice(); as n) { <p class="ww-error" role="alert">{{ n }}</p> }
    @if (error(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (items(); as list) {
      @if (!list.length) { <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.clock }}</th><th scope="col">{{ s.from }}</th><th scope="col">{{ s.to }}</th><th scope="col">{{ s.dueBefore }}</th>
            <th scope="col">{{ s.dueAfter }}</th><th scope="col">{{ s.shortens }}</th><th scope="col">{{ s.state }}</th><th scope="col">{{ s.proposedBy }}</th>
            <th scope="col">{{ s.actions }}</th></tr></thead>
          <tbody>@for (x of list; track x.id) {
            <tr><td>@if (x.workOrderId) { <a [routerLink]="['/work-orders', x.workOrderId]">{{ label(x) }}</a> } @else { {{ label(x) }} }</td>
              <td> v{{ x.fromVersion }}</td><td> v{{ x.toVersion }}</td><td> {{ x.dueBefore }}</td><td> {{ x.dueAfter }}</td>
              <td>@if (x.shortens) { <span class="ww-chip ww-chip--warning">{{ s.yes }}</span> } @else { {{ s.no }} }</td>
              <td><ww-status-badge [label]="stateWord(x.state)" [tone]="x.state === 'proposed' ? 'info' : x.state === 'approved' ? 'success' : 'neutral'" /></td>
              <td> {{ x.proposedByName ?? s.dash }}</td>
              <td><div class="ww-actions">
                  <button type="button" class="ww-btn ww-btn-sm" [disabled]="!!why(x) || busy()" [attr.aria-describedby]="why(x) ? 'vc-why-' + x.id : null" (click)="open('approve', x)">{{ s.approve }}</button>
                  <button type="button" class="ww-btn ww-btn-sm" [disabled]="!!why(x) || busy()" [attr.aria-describedby]="why(x) ? 'vc-why-' + x.id : null" (click)="open('reject', x)">{{ s.reject }}</button>
                </div>
                @if (why(x); as w) { <span class="ww-btn-why" [id]="'vc-why-' + x.id">{{ w }}</span> }</td></tr>
          }</tbody></table></div>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ s.loading }}</div></div>
    }

    @if (dialog(); as g) {
      <ww-wo-dialog [heading]="g.kind === 'approve' ? s.approveTitle : s.rejectTitle" [intro]="intro(g.change)" (dismissed)="close()">
        @let e = errors();
        <form class="ww-form" [attr.data-ww-form]="k.CLK_VERSION_DECIDE_FORM" (submit)="$event.preventDefault(); decide()" novalidate>
          <div class="ww-field" [class.is-invalid]="e['note']"><label for="vc-note">{{ s.note }} <span class="ww-req">{{ g.kind === 'reject' ? s.req : s.opt }}</span></label>
            <textarea class="ww-textarea" id="vc-note" rows="3" maxlength="500" [value]="note()" (input)="note.set($any($event.target).value)"
              [attr.aria-invalid]="e['note'] ? 'true' : null" aria-describedby="vc-note-e"></textarea>
            @if (e['note']) { <span class="ww-error" id="vc-note-e">{{ e['note'] }}</span> }</div>
          @if (g.kind === 'approve' && g.change.shortens) {
            <div class="ww-field" [class.is-invalid]="e['acceptShortening']"><div class="ww-check">
              <input type="checkbox" id="vc-accept" [checked]="accept()" (change)="accept.set($any($event.target).checked)"
                [attr.aria-invalid]="e['acceptShortening'] ? 'true' : null" aria-describedby="vc-accept-e" />
              <label for="vc-accept">{{ s.acceptShortening }}</label></div>
              @if (e['acceptShortening']) { <span class="ww-error" id="vc-accept-e">{{ e['acceptShortening'] }}</span> }</div>
          }
          @if (failure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
          <div class="ww-formfoot"><button class="ww-btn" [class.ww-btn--primary]="g.kind === 'approve'" [class.ww-btn--danger]="g.kind === 'reject'" type="submit" [disabled]="busy()">
              {{ g.kind === 'approve' ? s.approveChange : s.rejectChange }}</button>
            <button class="ww-btn" type="button" (click)="close()">{{ s.cancel }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class ClkVersionChanges implements OnInit {
  readonly s = clkR9.versionChanges;
  readonly k = { CLK_VERSION_DECIDE_FORM };
  private readonly api = inject(Api);
  private readonly title = inject(Title);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly session = inject(Session);
  readonly canAdminister = this.session.can('clocks.administer');
  private readonly me = this.session.me()?.user.id ?? '';

  readonly items = signal<ClockVersionChange[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);
  readonly dialog = signal<Decision | null>(null);
  readonly note = signal('');
  readonly accept = signal(false);
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);

  label = (x: ClockVersionChange) => x.clockLabel ?? fmt(this.s.clockOf, { id: x.clockId.slice(0, 8) });
  stateWord = (st: string) => this.s.states[st] ?? st;
  own = (x: ClockVersionChange) => x.proposedByYou ?? (!!x.proposedBy && x.proposedBy === this.me);
  why = (x: ClockVersionChange) => (!this.canAdminister ? this.s.needAdminister : x.state !== 'proposed' ? this.s.notOpen : this.own(x) ? this.s.ownProposal : '');
  intro = (x: ClockVersionChange) => fmt(this.s.decideIntro, { clock: this.label(x), from: x.fromVersion, to: x.toVersion, before: x.dueBefore, after: x.dueAfter });

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const r = await this.api.get<ClockVersionChange[] | { items: ClockVersionChange[] }>('/clocks/version-changes');
      this.items.set(Array.isArray(r) ? r : (r.items ?? []));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
  }

  open(kind: 'approve' | 'reject', change: ClockVersionChange): void {
    if (this.why(change)) return;
    this.note.set('');
    this.accept.set(false);
    this.errors.set({});
    this.failure.set(null);
    this.dialog.set({ kind, change });
  }

  close(): void {
    this.dirty.clear(CLK_VERSION_DECIDE_FORM);
    this.dialog.set(null);
  }

  async decide(): Promise<void> {
    const g = this.dialog();
    if (!g || this.busy()) return;
    const note = this.note().trim();
    const e: Record<string, string> = {};
    if (g.kind === 'reject' && !note) e['note'] = this.s.noteRequired;
    if (g.kind === 'approve' && g.change.shortens && !this.accept()) e['acceptShortening'] = this.s.shorteningRequired;
    this.errors.set(e);
    this.failure.set(null);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    try {
      await this.api.post(`/clocks/version-changes/${g.change.id}/${g.kind}`, { note: note || null, acceptShortening: g.kind === 'approve' ? this.accept() : null });
      this.close();
      this.toast.show(g.kind === 'approve' ? this.s.approved : this.s.rejected);
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe: Record<string, string> = {};
      for (const [k, v] of Object.entries(x.fieldErrors())) fe[k.charAt(0).toLowerCase() + k.slice(1)] = v;
      const known = Object.keys(fe).filter((k) => k === 'note' || k === 'acceptShortening');
      if (known.length) this.errors.set(Object.fromEntries(known.map((k) => [k, fe[k]])));
      else this.failure.set(`${this.s.failed}. ${x.problem?.detail ?? Object.values(fe)[0] ?? ''}`.trim());
    } finally {
      this.busy.set(false);
    }
  }
}
