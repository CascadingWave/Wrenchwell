import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { saf } from '../../core/strings/safety';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { EmptyState } from '../../shell/table/empty-state';
import { StatusBadge } from '../../shell/table/status-badge';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { WoDialog } from '../work-orders/dialog';
import { itemsOf, keepsOperation, messageOf, operationId } from '../pack-records/pack-models';
import { SafetyNav } from './safety-nav';
import { NoProcedureRow, Person, ProcedureRow, RetrainingTask, WarningRow, mapFieldErrors, readPeople, readProcedures } from './safety-models';

const REASON_MIN = 10;
const REASON_MAX = 500;
const CANCEL_MIN = 3;
const TRIGGERS = ['job_assignment_change', 'hazard_change', 'other'];

/** The local yyyy-MM-dd of today in the browser (a default the person may change; the server dates the record). */
function today(): string {
  const d = new Date();
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
}

/**
 * Run 12 R1e (SAF-17; spec R1 section 6): scr-saf-no-procedure (/safety/no-procedure, assets.view). The lockout-required assets with no
 * procedure linked and no locked exception claim in force, at the chosen site (Run 12 R1g D2: one site, the shell's or the person's first): asset, site, flagged by and when.
 */
@Component({
  selector: 'ww-safety-no-procedure',
  imports: [RouterLink, StateBanner, EmptyState, FriendlyPipe, ExactPipe, SafetyNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-safety-nav />
    <form role="search" class="ww-form" [attr.aria-label]="c.filter" (submit)="$event.preventDefault(); load()" novalidate>
      <div class="ww-field"><label for="np-site">{{ c.site }}</label>
        <select class="ww-select" id="np-site" name="siteId" (change)="siteId.set($any($event.target).value); load()">
          @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="siteId() === x.id">{{ x.name }}</option> }
        </select></div>
    </form>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (!list.length) { @if (!siteId()) { <ww-empty-state [title]="c.noSite" [body]="c.noSiteBody" /> } @else { <ww-empty-state [title]="s.none" [body]="s.noneBody" /> } }
      @else {
        <p class="ww-hint" role="status">{{ countLine() }}</p>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.asset }}</th><th scope="col">{{ s.site }}</th><th scope="col">{{ s.flaggedBy }}</th><th scope="col">{{ s.flaggedAt }}</th></tr></thead>
          <tbody>@for (r of list; track r.assetId) {
            <tr><td><a class="ww-rec" [routerLink]="['/assets', r.assetId]">{{ r.tag ? r.tag + ' ' + r.name : r.name }}</a></td><td>{{ siteName(r.siteId) }}</td>
              <td>{{ personName(r.flaggedBy) }}</td><td><time [attr.datetime]="r.flaggedAt" [title]="r.flaggedAt | exact">{{ r.flaggedAt | friendly }}</time></td></tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class NoProcedurePage implements OnInit {
  readonly s = saf.noProcedure;
  readonly c = saf.common;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  readonly siteId = signal(reportSite(this.session)); // Run 12 R1g (D2, F656)
  readonly rows = signal<NoProcedureRow[] | null>(null);
  readonly count = signal(0);
  readonly error = signal<ApiError | null>(null);
  readonly people = signal<Person[]>([]);
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  countLine = () => fmt(this.s.count, { n: this.count() });
  siteName = (id: string) => this.sites().find((x) => x.id === id)?.name ?? this.c.dash;
  personName = (id: string | null) => (id ? (this.people().find((p) => p.id === id)?.name ?? this.c.dash) : this.c.dash);

  ngOnInit(): void {
    void readPeople(this.api).then((p) => this.people.set(p));
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.rows.set(null);
    try {
      if (!this.siteId()) {
        this.count.set(0);
        this.rows.set([]); // no site of the person's own: never asked without one (the API refuses it 422)
        return;
      }
      const b = await this.api.get<{ items?: NoProcedureRow[]; count?: number }>('/assets/no-procedure', { siteId: this.siteId() });
      const list = itemsOf<NoProcedureRow>(b);
      this.count.set(typeof b?.count === 'number' ? b.count : list.length);
      this.rows.set(list);
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }
}

type RtDialog = { kind: 'complete' | 'cancel'; task: RetrainingTask } | { kind: 'new' } | null;

/**
 * Run 12 R1e (SAF-21; spec R1 section 6): scr-saf-retraining (/safety/retraining, qualifications.view). The retraining tasks: person,
 * procedure, revision, due, state and reason; Complete (trainer, a person here or a name, and the date; qualifications.create) records the
 * training; Cancel with a reason; New retraining task (pack_records.create) for other reasons. Entries survive a refused write.
 */
@Component({
  selector: 'ww-safety-retraining',
  imports: [StateBanner, EmptyState, StatusBadge, WoDialog, SafetyNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      @if (canCreate) { <button type="button" class="ww-btn" (click)="openNew()">{{ s.newTask }}</button> }</div>
    <ww-safety-nav />
    <form role="search" class="ww-form" [attr.aria-label]="c.filter" (submit)="$event.preventDefault(); load()" novalidate>
      <div class="ww-field"><label for="rt-doc">{{ s.filterProcedure }}</label>
        <select class="ww-select" id="rt-doc" name="documentId" (change)="documentId.set($any($event.target).value); load()">
          <option value="" [selected]="!documentId()">{{ s.anyProcedure }}</option>
          @for (p of procedures(); track p.id) { <option [value]="p.id" [selected]="documentId() === p.id">{{ p.identifier }}</option> }
        </select></div>
    </form>
    @if (done(); as m) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ m }}</p></div> }
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (!list.length) { <ww-empty-state [title]="s.none" [body]="s.noneBody" /> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ c.person }}</th><th scope="col">{{ c.procedure }}</th><th scope="col">{{ c.revision }}</th><th scope="col">{{ c.due }}</th>
            <th scope="col">{{ c.state }}</th><th scope="col">{{ s.trigger }}</th>@if (canComplete) { <th scope="col"><span class="ww-sr">{{ s.complete }}</span></th> }</tr></thead>
          <tbody>@for (t of list; track t.id) {
            <tr><td>{{ t.userName ?? c.dash }}</td><td>{{ procedureName(t.documentId) }}</td><td>{{ t.revisionNo }}</td><td>{{ t.dueOn ?? c.dash }}</td>
              <td><ww-status-badge [label]="stateLabel(t.state)" [tone]="t.state === 'done' ? 'success' : t.state === 'open' ? 'warning' : 'neutral'" /></td>
              <td>{{ triggerLabel(t.triggerKind) }}@if (t.reason) { <br /><span class="ww-muted">{{ t.reason }}</span> }</td>
              @if (canComplete) { <td>@if (t.state === 'open') {
                <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="completeName(t)" (click)="open({ kind: 'complete', task: t })">{{ s.complete }}</button>
                <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="cancelName(t)" (click)="open({ kind: 'cancel', task: t })">{{ s.cancelTask }}</button> }</td> }</tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }

    @if (dialog(); as dl) {
      @if (dl.kind === 'complete') {
        <ww-wo-dialog [heading]="s.completeTitle" [intro]="completeIntro(dl.task)" (dismissed)="close('retraining-complete')">
          <form data-ww-form="retraining-complete" class="ww-form" (submit)="$event.preventDefault(); complete(dl.task)" novalidate>
            @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
            <div class="ww-field" [class.is-invalid]="err()['trainer']"><label for="rc-trainer">{{ s.trainer }}</label>
              <select class="ww-select" id="rc-trainer" name="trainerUserId" [attr.aria-invalid]="err()['trainer'] ? 'true' : null" [attr.aria-describedby]="err()['trainer'] ? 'rc-trainer-e' : null" (change)="trainer.set($any($event.target).value)">
                <option value="" [selected]="!trainer()">{{ c.choose }}</option>
                @for (p of people(); track p.id) { <option [value]="p.id" [selected]="trainer() === p.id">{{ p.name }}</option> }
              </select>@if (err()['trainer']) { <span class="ww-error" id="rc-trainer-e">{{ err()['trainer'] }}</span> }</div>
            <div class="ww-field"><label for="rc-trainer-name">{{ s.trainerName }}</label>
              <input class="ww-input" id="rc-trainer-name" name="trainerName" maxlength="200" [value]="trainerName()" (input)="trainerName.set($any($event.target).value)" /></div>
            <div class="ww-field" [class.is-invalid]="err()['trainedOn']"><label for="rc-on">{{ s.trainedOn }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="rc-on" name="trainedOn" type="date" [value]="trainedOn()" [attr.aria-invalid]="err()['trainedOn'] ? 'true' : null" [attr.aria-describedby]="err()['trainedOn'] ? 'rc-on-e' : null" (input)="trainedOn.set($any($event.target).value)" />
              @if (err()['trainedOn']) { <span class="ww-error" id="rc-on-e">{{ err()['trainedOn'] }}</span> }</div>
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="close('retraining-complete')">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.complete }}</button></div>
          </form>
        </ww-wo-dialog>
      } @else if (dl.kind === 'cancel') {
        <ww-wo-dialog [heading]="s.cancelTitle" (dismissed)="close('retraining-cancel')">
          <form data-ww-form="retraining-cancel" class="ww-form" (submit)="$event.preventDefault(); cancel(dl.task)" novalidate>
            @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
            <div class="ww-field" [class.is-invalid]="err()['reason']"><label for="rx-reason">{{ c.reasonLabel }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="rx-reason" name="reason" rows="3" maxlength="500" [value]="reason()" [attr.aria-invalid]="err()['reason'] ? 'true' : null" [attr.aria-describedby]="err()['reason'] ? 'rx-reason-e' : null" (input)="reason.set($any($event.target).value)"></textarea>
              @if (err()['reason']) { <span class="ww-error" id="rx-reason-e">{{ err()['reason'] }}</span> }</div>
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="close('retraining-cancel')">{{ s.keep }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.cancelTask }}</button></div>
          </form>
        </ww-wo-dialog>
      } @else {
        <ww-wo-dialog [heading]="s.newTitle" [intro]="s.newIntro" (dismissed)="close('retraining-new')">
          <form data-ww-form="retraining-new" class="ww-form" (submit)="$event.preventDefault(); create()" novalidate>
            @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
            <fieldset class="ww-fieldset" [class.is-invalid]="err()['userIds']"><legend>{{ s.people }} <span class="ww-req">{{ c.req }}</span></legend>
              @for (p of people(); track p.id) {
                <div class="ww-check"><input type="checkbox" [id]="'rn-p-' + p.id" [checked]="chosen().includes(p.id)" (change)="toggle(p.id, $any($event.target).checked)" /><label [for]="'rn-p-' + p.id">{{ p.name }}</label></div>
              }
              @if (err()['userIds']) { <span class="ww-error">{{ err()['userIds'] }}</span> }
            </fieldset>
            <div class="ww-field" [class.is-invalid]="err()['documentId']"><label for="rn-doc">{{ c.procedure }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="rn-doc" name="documentId" [attr.aria-invalid]="err()['documentId'] ? 'true' : null" (change)="newDoc.set($any($event.target).value)">
                <option value="" [selected]="!newDoc()">{{ c.choose }}</option>
                @for (p of procedures(); track p.id) { <option [value]="p.id" [selected]="newDoc() === p.id">{{ p.identifier }}: {{ p.title }}</option> }
              </select>@if (err()['documentId']) { <span class="ww-error">{{ err()['documentId'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="err()['triggerKind']"><label for="rn-trigger">{{ s.trigger }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="rn-trigger" name="triggerKind" [attr.aria-invalid]="err()['triggerKind'] ? 'true' : null" (change)="trigger.set($any($event.target).value)">
                <option value="" [selected]="!trigger()">{{ c.choose }}</option>
                @for (t of triggers; track t) { <option [value]="t" [selected]="trigger() === t">{{ triggerLabel(t) }}</option> }
              </select>@if (err()['triggerKind']) { <span class="ww-error">{{ err()['triggerKind'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="err()['reason']"><label for="rn-reason">{{ c.reasonLabel }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="rn-reason" name="reason" rows="3" maxlength="500" [value]="reason()" [attr.aria-invalid]="err()['reason'] ? 'true' : null" [attr.aria-describedby]="err()['reason'] ? 'rn-reason-e' : null" (input)="reason.set($any($event.target).value)"></textarea>
              @if (err()['reason']) { <span class="ww-error" id="rn-reason-e">{{ err()['reason'] }}</span> }</div>
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="close('retraining-new')">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.create }}</button></div>
          </form>
        </ww-wo-dialog>
      }
    }
  `,
})
export class RetrainingPage implements OnInit {
  readonly s = saf.retraining;
  readonly c = saf.common;
  readonly triggers = TRIGGERS;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  readonly canComplete = this.session.can('qualifications.create');
  readonly canCreate = this.session.can('pack_records.create');
  readonly rows = signal<RetrainingTask[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly procedures = signal<ProcedureRow[]>([]);
  readonly people = signal<Person[]>([]);
  readonly documentId = signal('');
  readonly done = signal<string | null>(null);
  readonly dialog = signal<RtDialog>(null);
  readonly failure = signal<string | null>(null);
  readonly err = signal<Record<string, string>>({});
  readonly busy = signal(false);
  readonly trainer = signal('');
  readonly trainerName = signal('');
  readonly trainedOn = signal('');
  readonly reason = signal('');
  readonly chosen = signal<string[]>([]);
  readonly newDoc = signal('');
  readonly trigger = signal('');
  private op = operationId();
  stateLabel = (st: string) => this.s.states[st] ?? st;
  triggerLabel = (t: string) => this.s.triggers[t] ?? t;
  procedureName = (id: string) => this.procedures().find((p) => p.id === id)?.identifier ?? this.c.dash;
  completeName = (t: RetrainingTask) => fmt(this.s.completeName, { name: t.userName ?? '' });
  cancelName = (t: RetrainingTask) => fmt(this.s.cancelName, { name: t.userName ?? '' });
  completeIntro = (t: RetrainingTask) => fmt(this.s.completeIntro, { name: t.userName ?? '' });

  ngOnInit(): void {
    void readProcedures(this.api).then((p) => this.procedures.set(p));
    void readPeople(this.api).then((p) => this.people.set(p));
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.rows.set(itemsOf<RetrainingTask>(await this.api.get<unknown>('/retraining-tasks', { documentId: this.documentId() || null })));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }

  open(d: RtDialog): void {
    this.failure.set(null);
    this.err.set({});
    this.trainer.set('');
    this.trainerName.set('');
    this.trainedOn.set(today());
    this.reason.set('');
    this.chosen.set([]);
    this.newDoc.set(this.documentId());
    this.trigger.set('');
    this.op = operationId();
    this.dialog.set(d);
  }

  openNew(): void {
    this.open({ kind: 'new' });
  }

  close(key: string): void {
    this.dirty.clear(key);
    this.dialog.set(null);
  }

  toggle(id: string, on: boolean): void {
    this.chosen.set(on ? [...this.chosen().filter((x) => x !== id), id] : this.chosen().filter((x) => x !== id));
  }

  async complete(t: RetrainingTask): Promise<void> {
    const e: Record<string, string> = {};
    if (!this.trainer() && !this.trainerName().trim()) e['trainer'] = this.s.trainerRequired;
    if (!/^\d{4}-\d{2}-\d{2}$/.test(this.trainedOn())) e['trainedOn'] = this.s.trainedOnRequired;
    this.err.set(e);
    if (Object.keys(e).length) return;
    await this.write('retraining-complete', () => this.api.post(`/retraining-tasks/${t.id}/complete`, {
      trainerUserId: this.trainer() || null, trainerName: this.trainer() ? null : this.trainerName().trim(), trainedOn: this.trainedOn(), revisionNo: t.revisionNo,
    }), fmt(this.s.completed, { name: t.userName ?? '' }), { trainerUserId: 'trainer', trainerName: 'trainer', trainedOn: 'trainedOn' });
  }

  async cancel(t: RetrainingTask): Promise<void> {
    const reason = this.reason().trim();
    if (reason.length < CANCEL_MIN || reason.length > REASON_MAX) {
      this.err.set({ reason: fmt(this.c.reasonLength, { min: CANCEL_MIN, max: REASON_MAX }) });
      return;
    }
    this.err.set({});
    await this.write('retraining-cancel', () => this.api.post(`/retraining-tasks/${t.id}/cancel`, { reason }), this.s.cancelled, { reason: 'reason' });
  }

  async create(): Promise<void> {
    const e: Record<string, string> = {};
    const reason = this.reason().trim();
    if (!this.chosen().length) e['userIds'] = this.s.peopleRequired;
    if (!this.newDoc()) e['documentId'] = this.s.procedureRequired;
    if (!this.trigger()) e['triggerKind'] = this.s.triggerRequired;
    if (reason.length < REASON_MIN || reason.length > REASON_MAX) e['reason'] = fmt(this.c.reasonLength, { min: REASON_MIN, max: REASON_MAX });
    this.err.set(e);
    if (Object.keys(e).length) return;
    let made = 0;
    await this.write('retraining-new', async () => {
      const b = await this.api.post<unknown>('/retraining-tasks', { userIds: this.chosen(), documentId: this.newDoc(), triggerKind: this.trigger(), reason },
        { 'X-Client-Operation-Id': this.op });
      made = itemsOf(b).length;
    }, () => fmt(this.s.createdN, { n: made }), { userIds: 'userIds', documentId: 'documentId', triggerKind: 'triggerKind', reason: 'reason' });
  }

  private async write(key: string, call: () => Promise<unknown>, done: string | (() => string), names: Record<string, string>): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    this.done.set(null);
    try {
      await call();
      this.op = operationId();
      this.dirty.clear(key);
      this.dialog.set(null);
      const m = typeof done === 'string' ? done : done();
      this.done.set(m);
      this.toast.show(m);
      await this.load();
    } catch (x) {
      if (!keepsOperation(x)) this.op = operationId();
      const fe = mapFieldErrors(x, names);
      if (Object.keys(fe).length) this.err.set(fe);
      this.failure.set(keepsOperation(x) ? this.c.notSaved : messageOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }
}

/**
 * Run 12 R1e (SAF-35; spec R1 section 6): scr-saf-authorization-warnings (/safety/authorization-warnings, qualifications.view). The warnings
 * shown at assignment and start: when, person, work order, procedure, warning codes, acknowledged and the reason given; site and date filters.
 */
@Component({
  selector: 'ww-safety-warnings',
  imports: [RouterLink, StateBanner, EmptyState, FriendlyPipe, ExactPipe, SafetyNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.sw-filters{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end}.sw-filters > .ww-field{flex:1 1 160px;min-width:0}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-safety-nav />
    <form role="search" class="ww-form sw-filters" [attr.aria-label]="s.filter" (submit)="$event.preventDefault(); search()" novalidate>
      <div class="ww-field"><label for="sw-site">{{ c.site }}</label>
        <select class="ww-select" id="sw-site" name="siteId" (change)="siteId.set($any($event.target).value)">
          @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="siteId() === x.id">{{ x.name }}</option> }
        </select></div>
      <div class="ww-field"><label for="sw-from">{{ c.from }}</label><input class="ww-input" id="sw-from" name="from" type="date" [value]="from()" (input)="from.set($any($event.target).value)" /></div>
      <div class="ww-field" [class.is-invalid]="rangeError()"><label for="sw-to">{{ c.to }}</label><input class="ww-input" id="sw-to" name="to" type="date" [value]="to()" [attr.aria-invalid]="rangeError() ? 'true' : null" [attr.aria-describedby]="rangeError() ? 'sw-to-e' : null" (input)="to.set($any($event.target).value)" />
        @if (rangeError()) { <span class="ww-error" id="sw-to-e">{{ rangeError() }}</span> }</div>
      <div><button type="submit" class="ww-btn">{{ s.filter }}</button></div>
    </form>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (!list.length) { @if (!siteId()) { <ww-empty-state [title]="c.noSite" [body]="c.noSiteBody" /> } @else { <ww-empty-state [title]="s.none" [body]="s.noneBody" /> } }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ c.when }}</th><th scope="col">{{ s.user }}</th><th scope="col">{{ s.workOrder }}</th><th scope="col">{{ c.procedure }}</th>
            <th scope="col">{{ s.codes }}</th><th scope="col">{{ s.checkAt }}</th><th scope="col">{{ s.acknowledged }}</th><th scope="col">{{ s.reason }}</th></tr></thead>
          <tbody>@for (w of list; track w.shownAt + w.userId + w.workOrderId) {
            <tr><td><time [attr.datetime]="w.shownAt" [title]="w.shownAt | exact">{{ w.shownAt | friendly }}</time></td><td>{{ w.userName ?? c.dash }}</td>
              <td><a class="ww-rec" [routerLink]="['/work-orders', w.workOrderId]">{{ s.openOrder }}</a></td><td>{{ procedureName(w.documentId) }}</td>
              <td>{{ codesText(w.codes) }}</td><td>{{ checkLabel(w.checkAt) }}</td><td>{{ w.acknowledged ? c.yes : c.no }}</td><td>{{ w.overrideReason ?? c.dash }}</td></tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class AuthorizationWarningsPage implements OnInit {
  readonly s = saf.warnings;
  readonly c = saf.common;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  readonly siteId = signal(reportSite(this.session)); // Run 12 R1g (D2, F656)
  readonly from = signal('');
  readonly to = signal('');
  readonly rangeError = signal<string | null>(null);
  readonly rows = signal<WarningRow[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly procedures = signal<ProcedureRow[]>([]);
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  procedureName = (id: string | null) => (id ? (this.procedures().find((p) => p.id === id)?.identifier ?? this.c.dash) : this.c.dash);
  codesText = (codes: string[]) => codes.map((x) => this.s.codeText[x] ?? x).join(', ');
  checkLabel = (x: string) => this.s.checkText[x] ?? x;

  ngOnInit(): void {
    void readProcedures(this.api).then((p) => this.procedures.set(p));
    void this.load();
  }

  search(): void {
    if (this.from() && this.to() && this.to() < this.from()) {
      this.rangeError.set(this.s.rangeInvalid);
      return;
    }
    this.rangeError.set(null);
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      if (!this.siteId()) {
        this.rows.set([]); // no site of the person's own: never asked without one (the API refuses it 422)
        return;
      }
      this.rows.set(itemsOf<WarningRow>(await this.api.get<unknown>('/qualifications/warnings', { siteId: this.siteId(), from: this.from() || null, to: this.to() || null })));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }
}

/**
 * Run 12 R1g (D2, reverses F645; fork F656): the site a site-scoped Safety report opens on. The shell switcher's site when it is one of the
 * person's sites; with the switcher on all sites ('') the person's first site, as scheduling/pln-backlog.ts picks (the API answers these
 * reports for one site only, so they are never asked without one); '' only when the person has no site.
 */
export function reportSite(session: Session): string {
  const own = session.me()?.sites ?? [];
  const chosen = session.siteId();
  return own.some((x) => x.id === chosen) ? chosen : (own[0]?.id ?? '');
}
