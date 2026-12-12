import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { wo } from '../../core/strings/work-orders';
import { wo3 } from '../../core/strings/work-orders-r3b';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { PersonCertBadge } from '../identity/person-cert-badge'; // Run 14 R6 (REF-59)
import { WOM_ASSIGN_FORM } from './form-keys';
import { WorkOrderView, problemCode, problemDetail, statusText } from './models';
import { AssignResult, Candidate, QualificationWarning, UNASSIGNABLE_STATUSES, itemsOf, warningText, warningsOf } from './models-r3b';

/** Free text of the override reason (the server repeats the limit). */
const REASON_MAX = 1000;

/**
 * scr-wom-assign (/work-orders/:id/assign; WOM-09 AS1, WOM-11; contract F47, F48, F51): one form (data-ww-form wom-assign).
 * People are checkboxes labelled with their names (active users, GET /users); a team is optional (GET /teams). Ticking a
 * person asks the server for that person's qualification warnings (GET assignment-check; warnings never block, D6) and
 * shows them inline; with any warning the form asks "I understand and want to assign anyway" and a reason, and the
 * submit reads "Assign anyway". Nobody chosen is refused at the field ("Choose someone to assign"). POST assignments
 * {userIds, teamId, acknowledgeWarnings, reason}: 409 qualification_warning shows the server's warnings; a refused
 * person is named; success returns to the detail with a toast. Cancel clears the form's unsaved key.
 */
@Component({
  selector: 'ww-wo-assign',
  imports: [RouterLink, StateBanner, PersonCertBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'ww-wo' },
  styles: [`
    :host{display:block;min-width:0}
    h1{overflow-wrap:anywhere}
    .ww-as-people{max-height:22rem;overflow:auto}
    .ww-as-people label{overflow-wrap:anywhere}
    .ww-as-warn ul{margin:var(--ww-s2) 0 0;padding-left:var(--ww-s4)}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/work-orders">{{ c3.crumbList }}</a></li>
      <li><a [routerLink]="['/work-orders', id]">{{ w()?.number ?? '' }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ heading() }}</h1>
      <p class="ww-sub">@if (w(); as v) { {{ v.title }}. } {{ s.intro }}</p></div></div>
    @if (!canAssign) {
      <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
    } @else if (loadError(); as e) {
      <ww-state [error]="e" [what]="s.what" (retry)="load()" />
    } @else if (w(); as v) {
      @if (sealed(v)) {
        <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span>
          <div><h2>{{ s.sealedTitle }}</h2><p>{{ sealedText(v) }}</p></div></div>
      } @else {
        <ww-state [error]="actionError()" [what]="s.what" (retry)="load()" />
        @if (failure(); as f) {
          <div class="ww-banner ww-banner--error" role="alert" id="as-fail" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
            <div><h2>{{ f.title }}</h2><p>{{ f.body }}</p></div></div>
        }
        <form class="ww-form" [attr.data-ww-form]="formKey" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); submit(v)" novalidate>
          <fieldset class="ww-fieldset ww-field" [class.is-invalid]="errors()['who']" aria-describedby="as-who-e">
            <legend id="as-who">{{ s.people }} <span class="ww-req">{{ s.peopleHint }}</span></legend>
            @if (people().length > 8) {
              <div class="ww-field"><label for="as-find">{{ s.find }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="as-find" name="as-find" type="search" maxlength="100" data-ww-nodirty [value]="find()" (input)="find.set($any($event.target).value)" aria-describedby="as-find-h" />
                <span class="ww-hint" id="as-find-h">{{ s.findHint }}</span></div>
            }
            <div class="ww-as-people">
              @for (p of shown(); track p.id) {
                <div class="ww-check"><input type="checkbox" [id]="'as-p-' + p.id" [name]="'as-p-' + p.id" [checked]="chosen().includes(p.id)" (change)="toggle(p, $any($event.target).checked)" />
                  <label [for]="'as-p-' + p.id">{{ p.name }} <ww-person-cert-badge [certification]="p.certification" />@if (warned(p.id)) { <span class="ww-chip ww-chip--warning">{{ p3.warning }}</span> }</label></div>
              } @empty {
                <p class="ww-muted">{{ people().length ? s.noMatch : s.noPeople }}</p>
              }
            </div>
            @if (errors()['who']) { <span class="ww-error" id="as-who-e" role="alert">{{ s.nobody }}. {{ s.nobodyBody }}</span> }
          </fieldset>
          @if (teams().length) {
            <div class="ww-field"><label for="as-team">{{ s.team }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="as-team" name="as-team" (change)="teamId.set($any($event.target).value)" aria-describedby="as-team-h">
                <option value="" [selected]="!teamId()">{{ s.noTeam }}</option>
                @for (t of teams(); track t.id) { <option [value]="t.id" [selected]="t.id === teamId()">{{ t.name }}</option> }
              </select>
              <span class="ww-hint" id="as-team-h">{{ s.teamHint }}</span></div>
          }
          @if (checking()) { <p class="ww-hint" role="status">{{ s.checking }}</p> }
          @if (warnings().length) {
            <div class="ww-banner ww-banner--hold ww-as-warn" role="status" aria-live="polite" data-testid="assign-warning"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
              <div><h2>{{ s.warnTitle }}</h2>
                <ul>@for (x of warnings(); track $index) { <li>{{ warnLine(x) }}</li> }</ul>
                <p>{{ s.warnBody }}</p></div></div>
          }
          @if (needsAck()) {
            <div class="ww-field" [class.is-invalid]="errors()['ack']">
              <div class="ww-check"><input type="checkbox" id="as-ack" name="as-ack" [checked]="ack()" (change)="ack.set($any($event.target).checked)"
                [attr.aria-invalid]="!!errors()['ack']" aria-describedby="as-ack-e" />
                <label for="as-ack">{{ s.ack }}</label></div>
              @if (errors()['ack']) { <span class="ww-error" id="as-ack-e">{{ errors()['ack'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="errors()['reason']"><label for="as-reason">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="as-reason" name="as-reason" rows="3" [attr.maxlength]="reasonMax" [value]="reason()" (input)="reason.set($any($event.target).value)"
                [attr.aria-invalid]="!!errors()['reason']" aria-describedby="as-reason-h as-reason-e"></textarea>
              <span class="ww-hint" id="as-reason-h">{{ s.reasonHint }}</span>
              @if (errors()['reason']) { <span class="ww-error" id="as-reason-e">{{ errors()['reason'] }}</span> }</div>
          }
          <div class="ww-formfoot">
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ submitLabel() }}</button>
            <button class="ww-btn" type="button" (click)="cancel()">{{ c.cancel }}</button>
          </div>
        </form>
      }
    } @else {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ s.loading }}</div>
    }
  `,
})
export class WorkOrderAssignPage implements OnInit {
  readonly s = wo3.assign;
  readonly p3 = wo3.panel;
  readonly c = wo.common;
  readonly c3 = { crumbList: wo.list.title };
  readonly formKey = WOM_ASSIGN_FORM;
  readonly reasonMax = REASON_MAX;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly session = inject(Session);
  readonly canAssign = this.session.can('work_orders.assign');

  id = '';
  readonly w = signal<WorkOrderView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly failure = signal<{ title: string; body: string } | null>(null);
  readonly people = signal<Candidate[]>([]);
  readonly teams = signal<Candidate[]>([]);
  readonly find = signal('');
  readonly chosen = signal<string[]>([]);
  readonly teamId = signal('');
  /** Warnings per person, as the server answered the check (or the 409 of a submit). */
  readonly warnBy = signal<Record<string, QualificationWarning[]>>({});
  /** People whose warnings still need the tick and a reason (the check's acknowledgementNeeded; false once overridden on this order). */
  readonly ackBy = signal<Record<string, boolean>>({});
  readonly pending = signal(0);
  readonly checking = computed(() => this.pending() > 0);
  readonly ack = signal(false);
  readonly reason = signal('');
  readonly errors = signal<Record<string, string>>({});
  readonly busy = signal(false);

  readonly heading = computed(() => fmt(this.s.title, { number: this.w()?.number ?? '' }));
  readonly shown = computed(() => {
    const q = this.find().trim().toLowerCase();
    return q ? this.people().filter((p) => p.name.toLowerCase().includes(q) || this.chosen().includes(p.id)) : this.people();
  });
  /** The warnings of the people chosen now. */
  readonly warnings = computed(() => this.chosen().flatMap((id) => this.warnBy()[id] ?? []));
  readonly needsAck = computed(() => this.chosen().some((id) => this.ackBy()[id] ?? (this.warnBy()[id]?.length ?? 0) > 0));
  readonly submitLabel = computed(() => (this.needsAck() ? this.s.submitAnyway : !this.chosen().length && this.teamId() ? this.s.submitTeam : this.s.submit));

  warned = (id: string) => this.chosen().includes(id) && (this.warnBy()[id]?.length ?? 0) > 0;
  sealed = (v: WorkOrderView) => UNASSIGNABLE_STATUSES.includes(v.status);
  sealedText = (v: WorkOrderView) => fmt(this.s.sealedBody, { status: statusText(v.status, v.statusLabel).toLowerCase() });
  private nameOf = (id: string) => this.people().find((p) => p.id === id)?.name ?? '';
  warnLine = (x: QualificationWarning) => warningText(x, this.nameOf(x.userId) || this.c.dash);

  ngOnInit(): void {
    this.route.paramMap.subscribe((p) => {
      this.id = p.get('id') ?? '';
      void this.load();
    });
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.w.set(null);
    if (!this.canAssign) return;
    try {
      const [v, users, teams] = await Promise.all([
        this.api.get<WorkOrderView>(`/work-orders/${this.id}`),
        this.api.get<unknown>('/users', { pageSize: 100, status: 'active' }).catch(() => ({ items: [] })),
        this.session.can('teams.view') ? this.api.get<unknown>('/teams', { pageSize: 100, status: 'active' }).catch(() => ({ items: [] })) : Promise.resolve({ items: [] }),
      ]);
      const byName = (a: Candidate, b: Candidate) => a.name.localeCompare(b.name);
      this.people.set(itemsOf<{ id: string; fullName?: string; name?: string; status?: string; certification?: Candidate['certification'] }>(users)
        .filter((u) => !u.status || u.status === 'active')
        .map((u) => ({ id: u.id, name: u.fullName ?? u.name ?? '', certification: u.certification ?? null })).sort(byName));
      this.teams.set(itemsOf<{ id: string; name: string; status?: string }>(teams).filter((t) => !t.status || t.status === 'active').map((t) => ({ id: t.id, name: t.name })).sort(byName));
      this.w.set(v);
      setTimeout(() => document.getElementById('page-h')?.focus());
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  toggle(p: Candidate, on: boolean): void {
    this.chosen.update((c) => (on ? (c.includes(p.id) ? c : [...c, p.id]) : c.filter((x) => x !== p.id)));
    this.errors.update((e) => {
      const rest = { ...e };
      delete rest['who'];
      return rest;
    });
    if (on && !(p.id in this.warnBy())) void this.check(p.id);
  }

  /** WOM-11-AC2: the person's warnings for this order (never a block). */
  private async check(userId: string): Promise<void> {
    this.pending.update((n) => n + 1);
    try {
      const body = await this.api.get<unknown>(`/work-orders/${this.id}/assignment-check`, { userId });
      const list = warningsOf(body).map((x) => ({ ...x, userId: x.userId ?? userId }));
      const needed = (body as { acknowledgementNeeded?: boolean } | null)?.acknowledgementNeeded;
      this.warnBy.update((m) => ({ ...m, [userId]: list }));
      this.ackBy.update((m) => ({ ...m, [userId]: needed ?? list.length > 0 }));
    } catch {
      // the submit repeats the check: an unacknowledged warning comes back as 409 qualification_warning
    } finally {
      this.pending.update((n) => n - 1);
    }
  }

  async submit(v: WorkOrderView): Promise<void> {
    if (this.busy()) return;
    this.failure.set(null);
    this.actionError.set(null);
    const errs: Record<string, string> = {};
    const users = this.chosen();
    const team = this.teamId() || null;
    if (!users.length && !team) errs['who'] = this.s.nobody;
    const warned = this.needsAck();
    if (warned && !this.ack()) errs['ack'] = this.s.ackRequired;
    if (warned && !this.reason().trim()) errs['reason'] = this.s.reasonRequired;
    this.errors.set(errs);
    if (Object.keys(errs).length) {
      setTimeout(() => document.getElementById(errs['who'] ? (users.length ? 'as-team' : `as-p-${this.people()[0]?.id ?? ''}`) : errs['ack'] ? 'as-ack' : 'as-reason')?.focus());
      return;
    }
    this.busy.set(true);
    try {
      const res = await this.api.post<AssignResult>(`/work-orders/${v.id}/assignments`, {
        userIds: users, teamId: team, acknowledgeWarnings: warned && this.ack(), reason: warned ? this.reason().trim() : null,
      });
      const done = res.assignments ?? [];
      const refused = res.refused ?? [];
      const refusedNames = refused.map((r) => (r.userId ? this.nameOf(r.userId) : this.teams().find((t) => t.id === r.teamId)?.name) || r.message || '').filter((x) => x);
      if (!done.length && refused.length) {
        this.failure.set({ title: this.s.refusedTitle, body: refused.map((r) => r.message || '').filter((x) => x).join(' ') || refusedNames.join(', ') });
        setTimeout(() => document.getElementById('as-fail')?.focus());
        return;
      }
      const names = done.map((a) => a.name || (a.userId ? this.nameOf(a.userId) : this.teams().find((t) => t.id === a.teamId)?.name) || '').filter((x) => x);
      const assigned = (names.length ? names : [...users.map(this.nameOf), ...(team ? [this.teams().find((t) => t.id === team)?.name ?? ''] : [])]).join(', ');
      this.dirty.clear(this.formKey);
      this.toast.show(refused.length ? fmt(this.s.savedSome, { number: v.number, names: assigned, refused: refusedNames.join(', ') }) : fmt(this.s.saved, { number: v.number, names: assigned }));
      await this.router.navigate(['/work-orders', v.id]);
    } catch (x) {
      this.failed(x);
    } finally {
      this.busy.set(false);
    }
  }

  private failed(x: unknown): void {
    if (!(x instanceof ApiError)) throw x;
    const code = problemCode(x);
    if (code === 'qualification_warning') {
      // the server's warnings (the check may not have run yet): shown inline, the box and reason asked
      const list = warningsOf(x.body);
      const by: Record<string, QualificationWarning[]> = {};
      for (const w of list) (by[w.userId] ??= []).push(w);
      this.warnBy.update((m) => ({ ...m, ...by }));
      this.ackBy.update((m) => ({ ...m, ...Object.fromEntries(Object.keys(by).map((k) => [k, true])) }));
      this.errors.set({ ack: this.s.ackRequired });
      setTimeout(() => document.getElementById('as-ack')?.focus());
      return;
    }
    if (x.status === 422) {
      const f = x.fieldErrors();
      const e: Record<string, string> = {};
      if (f['reason']) e['reason'] = f['reason'];
      if (f['userIds'] || f['teamId']) e['who'] = this.s.nobody;
      if (Object.keys(e).length) {
        this.errors.set(e);
        return;
      }
    }
    if (x.status === 412 || x.kind === 'denied' || x.kind === 'unavailable' || x.kind === 'rate-limited') {
      this.actionError.set(x);
      return;
    }
    this.failure.set({ title: this.s.notSavedTitle, body: `${problemDetail(x) || this.c.notSavedBody} ${this.s.notSavedBody}`.trim() });
    setTimeout(() => document.getElementById('as-fail')?.focus());
  }

  cancel(): void {
    this.dirty.clear(this.formKey);
    void this.router.navigate(['/work-orders', this.id]);
  }
}
