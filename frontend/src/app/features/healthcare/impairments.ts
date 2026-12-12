import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { FormsModule } from '@angular/forms';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { hcf } from '../../core/strings/healthcare';
import { uuidv7 } from '../assets/models';
import { HealthcareNav } from './healthcare-pages';

/** A board or history row (GET /healthcare/impairments/board|history). */
interface ImpRow {
  recordId: string; number: string; site: string | null; building: string | null; system: string | null; startAt: string; elapsedMinutes: number; status: string;
  overLimit: boolean; internalLimitPassed: boolean; response: string | null; noResponseRecorded: boolean; restoredAt: string | null; closedAt: string | null; late: boolean;
}

export interface ImpEntry { id: string; kind: string; status: string; occurredAt: string; fields: Record<string, string | null> }

/**
 * FX5 review (HCF-22-AC4, F2); Run 15 K FX15-2: the response a correction replaces: the recorded response entry with the greatest occurredAt
 * (compared as instants, whatever the array order); on a tie, or an unreadable instant, the later array position; else null.
 */
export const currentResponse = (entries: readonly ImpEntry[] | null | undefined): ImpEntry | null => {
  let best: ImpEntry | null = null;
  let bestAt = Number.NaN;
  for (const e of entries ?? []) {
    if (e.kind !== 'response' || e.status !== 'recorded') continue;
    const at = Date.parse(e.occurredAt);
    if (best === null || !(at < bestAt)) { best = e; bestAt = at; }
  }
  return best;
};

/**
 * Run 15 K FX15-3: the screen state of a failed impairment write (create and detail forms). Not an ApiError or 'unavailable': the "not saved"
 * banner and the same operation id (a retry replays). Otherwise the field errors, the banner only when there is no field error (one message
 * for one mistake), and a new operation id.
 */
export const impairmentErrorState = (e: unknown, notSaved: string): { err: Record<string, string>; banner: string | null; renewOp: boolean } => {
  if (!(e instanceof ApiError) || e.kind === 'unavailable') return { err: {}, banner: notSaved, renewOp: false };
  const err = e.fieldErrors();
  return { err, banner: Object.keys(err).length > 0 ? null : e.message, renewOp: true };
};

/** The response POST body; a correction (a response already recorded) names the response it replaces and says why. */
export const responseBody = (
  input: { choice: string | null; me: string | null; responseAt: string | null; responseLate: string | null; reason: string | null },
  current: ImpEntry | null,
): Record<string, unknown> => {
  const body: Record<string, unknown> = {
    choice: input.choice || null, decidedBy: input.me, carriedOutBy: input.me,
    occurredAt: input.responseAt ? new Date(input.responseAt).toISOString() : null, lateReason: input.responseLate || null, clientCapturedAt: null,
  };
  if (current) { body['refEntryId'] = current.id; body['reason'] = (input.reason ?? '').trim(); }
  return body;
};

/** A correction needs a reason of 3 to 500 characters (trimmed); a first response needs none. */
export const correctionReasonError = (reason: string | null | undefined, current: ImpEntry | null): string | null => {
  if (!current) return null;
  const n = (reason ?? '').trim().length;
  return n < 3 || n > 500 ? hcf.imp.correctionReason : null;
};

/** GET /healthcare/impairments/{id}. */
interface ImpView {
  id: string; title: string; status: string; siteId: string; locationNodeId: string | null; fields: Record<string, string | null>; startAt: string; restoredAt: string | null;
  elapsedSeconds: number; elapsedMinutes: number; overLimit: boolean; limitHours: number; internalLimitHours: number | null; internalLimitPassed: boolean;
  responseValue: string | null; limitPassedNoResponse: boolean; late: boolean; lateReason: string | null; entries: ImpEntry[]; warningsNotDeliveredOffline: string[];
  earlyWarningSet?: boolean; warningRolesNamed?: boolean; escalationRolesNamed?: boolean;
}

const s = hcf.imp;
/** "10 h 0 min": whole minutes, truncated (RC5: the flag is decided on exact seconds by the server). */
export const elapsedText = (minutes: number): string => fmt(s.minutes, { h: String(Math.floor(minutes / 60)), m: String(minutes % 60) });
export const responseText = (code: string | null | undefined): string =>
  code === 'evacuated' ? s.evacuated : code === 'fire_watch_established' ? s.fireWatch : code === 'not_required_restored_within_limit' ? s.notRequired : hcf.common.dash;

/**
 * Run 13b R2 (HCF-28; F1520): /healthcare/impairments and /healthcare/impairments/history (healthcare.view): the board of open and restored
 * impairments and the history of closed ones, one table each (the list pattern), each row opening its record. Facts only: elapsed and the
 * "more than the limit" flag from the stored instants; never a verdict on a response.
 */
@Component({
  selector: 'ww-hcf-imp-board',
  imports: [RouterLink, HealthcareNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      @if (!history && canCreate) { <a class="ww-btn ww-btn--primary" routerLink="/healthcare/impairments/new">{{ s.open }}</a> }</div>
    <ww-hcf-nav />
    @if (failed()) { <p class="ww-hint" role="alert">{{ c.notSaved }}</p> }
    @if (rows(); as list) {
      @if (list.length === 0) { <p class="ww-hint" data-testid="hcf-imp-empty">{{ history ? s.emptyHistory : s.empty }}</p> } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="hcf-imp-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.record }}</th><th scope="col">{{ s.building }}</th><th scope="col">{{ s.system }}</th><th scope="col">{{ s.startAt }}</th>
            <th scope="col">{{ s.elapsed }}</th><th scope="col">{{ s.over }}</th><th scope="col">{{ s.response }}</th><th scope="col">{{ s.status }}</th></tr></thead>
          <tbody>@for (r of list; track r.recordId) {
            <tr><td><a [routerLink]="['/healthcare/impairments', r.recordId]">{{ r.number }}</a></td><td>{{ r.building ?? c.dash }}</td><td>{{ r.system ?? c.dash }}</td>
              <td>{{ r.startAt }}</td><td>{{ elapsed(r.elapsedMinutes) }}</td>
              <td>@if (r.overLimit) { <span class="ww-chip ww-chip--warn" data-testid="hcf-over-limit">{{ s.over }}</span> } @else { {{ s.no }} }</td>
              <td>{{ resp(r.response) }} @if (r.noResponseRecorded) { <span class="ww-chip ww-chip--warn">{{ s.noResponse }}</span> }</td><td>{{ r.status }}</td></tr>
          }</tbody></table></div>
      }
    }
  `,
})
export class ImpairmentBoardPage implements OnInit {
  readonly s = s;
  readonly c = hcf.common;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  readonly history = this.route.snapshot.data['history'] === true;
  readonly title = this.history ? s.historyTitle : s.title;
  readonly canCreate = inject(Session).can('healthcare.create');
  readonly rows = signal<ImpRow[] | null>(null);
  readonly failed = signal(false);
  elapsed = elapsedText;
  resp = responseText;

  ngOnInit(): void {
    void this.api.get<{ items: ImpRow[] }>(this.history ? '/healthcare/impairments/history' : '/healthcare/impairments/board').then(
      (v) => this.rows.set(v.items ?? []), () => this.failed.set(true));
  }
}

/**
 * Run 13b R2 (HCF-19): /healthcare/impairments/new (healthcare.create): the site, the building or portion, the system (named when it is not
 * an asset), the shut-down time, the reason, and the late reason when it is entered late. One operation id per form (a retry replays).
 */
@Component({
  selector: 'ww-hcf-imp-new',
  imports: [FormsModule, HealthcareNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.newTitle }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.newTitle }}</h1></div></div>
    <ww-hcf-nav />
    <form class="ww-form" data-ww-form="hcf-impairment-new" (ngSubmit)="save()" (input)="banner.set(null)" (change)="banner.set(null)">
      <label for="hcf-site">{{ c.site }}</label>
      <select id="hcf-site" name="site" [(ngModel)]="siteId" (ngModelChange)="locationNodeId = ''" required>@for (x of sites(); track x.id) { <option [value]="x.id">{{ x.name }}</option> }</select>
      @if (err()['siteId']) { <p class="ww-err" role="alert">{{ err()['siteId'] }}</p> }
      <label for="hcf-loc">{{ s.location }}</label>
      <select id="hcf-loc" name="loc" [(ngModel)]="locationNodeId" required>@for (l of locations(); track l.id) { @if (l.siteId === siteId) { <option [value]="l.id">{{ l.label }}</option> } }</select>
      @if (err()['locationNodeId']) { <p class="ww-err" role="alert">{{ err()['locationNodeId'] }}</p> }
      <label for="hcf-sys">{{ s.systemLabel }}</label><input id="hcf-sys" name="sys" [(ngModel)]="systemLabel" maxlength="200" />
      @if (err()['systemLabel']) { <p class="ww-err" role="alert">{{ err()['systemLabel'] }}</p> }
      <label for="hcf-start">{{ s.startAt }}</label><input id="hcf-start" name="start" type="datetime-local" [(ngModel)]="startAt" required />
      @if (err()['startAt']) { <p class="ww-err" role="alert">{{ err()['startAt'] }}</p> }
      <label for="hcf-reason">{{ s.reason }}</label><textarea id="hcf-reason" name="reason" [(ngModel)]="reason" maxlength="500" required></textarea>
      @if (err()['reason']) { <p class="ww-err" role="alert">{{ err()['reason'] }}</p> }
      <label for="hcf-late">{{ s.lateReason }}</label><textarea id="hcf-late" name="late" [(ngModel)]="lateReason" maxlength="500"></textarea>
      @if (err()['late_reason'] || err()['lateReason']) { <p class="ww-err" role="alert">{{ err()['late_reason'] || err()['lateReason'] }}</p> }
      @if (banner()) { <p class="ww-hint" role="alert">{{ banner() }}</p> }
      <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.save }}</button>
    </form>
  `,
})
export class ImpairmentNewPage implements OnInit {
  readonly s = s;
  readonly c = hcf.common;
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  readonly sites = signal<{ id: string; name: string }[]>([]);
  readonly locations = signal<{ id: string; siteId: string; label: string }[]>([]);
  readonly err = signal<Record<string, string>>({});
  readonly banner = signal<string | null>(null);
  readonly busy = signal(false);
  siteId = '';
  locationNodeId = '';
  systemLabel = '';
  startAt = '';
  reason = '';
  lateReason = '';
  private op = uuidv7();

  ngOnInit(): void {
    void this.api.get<{ id: string; name: string }[] | { items: { id: string; name: string }[] }>('/sites').then((v) => {
      const list = Array.isArray(v) ? v : (v.items ?? []);
      this.sites.set(list);
      this.siteId = this.siteId || list[0]?.id || '';
    });
    void this.api.get<{ locations: { id: string; siteId: string; label: string; open: boolean }[] }>('/assets/lookups').then((v) => this.locations.set((v.locations ?? []).filter((l) => l.open)));
    this.systemLabel = this.route.snapshot.queryParamMap.get('system') ?? '';
  }

  save(): void {
    this.busy.set(true);
    this.err.set({});
    this.banner.set(null);
    const body = {
      siteId: this.siteId || null, locationNodeId: this.locationNodeId || null, systemAssetId: this.route.snapshot.queryParamMap.get('asset'),
      systemLabel: this.systemLabel || null, startAt: this.startAt ? new Date(this.startAt).toISOString() : null, reason: this.reason || null,
      lateReason: this.lateReason || null, clientCapturedAt: null, clientRecordKey: null,
    };
    void this.api.post<{ id: string }>('/healthcare/impairments', body, { 'X-Client-Operation-Id': this.op }).then(
      (v) => { this.busy.set(false); void this.router.navigate(['/healthcare/impairments', v.id]); },
      (e: unknown) => {
        this.busy.set(false);
        const st = impairmentErrorState(e, this.c.notSaved);
        this.err.set(st.err);
        this.banner.set(st.banner);
        if (st.renewOp) this.op = uuidv7();
      });
  }
}

/**
 * Run 13b R2 (HCF-20 to HCF-25): /healthcare/impairments/:id (healthcare.view): the record with the limit applied, elapsed (truncated
 * minutes), the "more than the limit" flag, the response and its entries, and the two person's acts of this page: the response (exactly two
 * choices) and the restoration. The sign-off is made by a different person (the generic signing of the record page).
 */
@Component({
  selector: 'ww-hcf-imp-detail',
  imports: [FormsModule, RouterLink, HealthcareNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/healthcare/impairments">{{ s.navBoard }}</a></li><li aria-current="page">{{ s.detailTitle }}</li></ol></nav>
    @if (view(); as v) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ v.title }}</h1><p class="ww-sub">{{ v.status }}</p></div></div>
      <ww-hcf-nav />
      <section class="ww-card" aria-labelledby="imp-facts"><h2 id="imp-facts">{{ s.detailTitle }}</h2>
        <dl class="ww-dl">
          <dt>{{ s.startAt }}</dt><dd>{{ v.startAt }}</dd>
          <dt>{{ s.elapsed }}</dt><dd data-testid="hcf-elapsed">{{ elapsed(v.elapsedMinutes) }}</dd>
          <dt>{{ s.over }}</dt><dd data-testid="hcf-over">{{ v.overLimit ? s.yes : s.no }}</dd>
          <dt>{{ s.response }}</dt><dd data-testid="hcf-response">{{ resp(v.responseValue) }}</dd>
          @if (v.limitPassedNoResponse) { <dt>{{ s.noResponse }}</dt><dd>{{ s.yes }}</dd> }
          @if (v.restoredAt) { <dt>{{ s.restoredAt }}</dt><dd>{{ v.restoredAt }}</dd> }
        </dl>
        <p class="ww-hint">{{ limitLine(v) }}</p>
        @if (v.internalLimitHours) { <p class="ww-hint">{{ internalLine(v) }}</p> }
        @if (v.warningsNotDeliveredOffline.length) { <p class="ww-hint">{{ s.offline }}</p> }
        @if (v.earlyWarningSet === false) { <p class="ww-hint" data-testid="hcf-no-early-warning">{{ s.noEarlyWarning }}</p> }
        @if (v.warningRolesNamed === false) { <p class="ww-hint" data-testid="hcf-no-recipients">{{ s.noRecipients }}</p> }
        @if (v.escalationRolesNamed === false) { <p class="ww-hint" data-testid="hcf-no-escalation">{{ s.noEscalation }}</p> }
      </section>
      @if (banner()) { <p class="ww-hint" role="alert">{{ banner() }}</p> }
      @if (v.status === 'open' || v.status === 'restored') {
        <form class="ww-form ww-card" data-ww-form="hcf-impairment-response" (ngSubmit)="respond(v)" (input)="banner.set(null)" (change)="banner.set(null)" aria-labelledby="imp-resp"><h2 id="imp-resp">{{ s.respond }}</h2>
          <fieldset><legend>{{ s.choice }}</legend>
            <label><input type="radio" name="choice" value="evacuated" [(ngModel)]="choice" /> {{ s.evacuated }}</label>
            <label><input type="radio" name="choice" value="fire_watch_established" [(ngModel)]="choice" /> {{ s.fireWatch }}</label></fieldset>
          @if (err()['choice']) { <p class="ww-err" role="alert">{{ err()['choice'] }}</p> }
          <label for="imp-rat">{{ s.occurredAt }}</label><input id="imp-rat" name="rat" type="datetime-local" [(ngModel)]="responseAt" />
          <label for="imp-rlate">{{ s.lateReason }}</label><input id="imp-rlate" name="rlate" [(ngModel)]="responseLate" maxlength="500" />
          @if (current(v); as cur) {
            <p class="ww-hint" data-testid="hcf-current-response">{{ s.currentResponse }} {{ resp(cur.fields['choice']) }}</p>
            <label for="imp-rcorr">{{ s.correctionLabel }}</label>
            <input id="imp-rcorr" name="rcorr" [(ngModel)]="correction" minlength="3" maxlength="500" required data-testid="hcf-correction-reason" />
            @if (err()['reason']) { <p class="ww-err" role="alert">{{ err()['reason'] }}</p> }
          }
          <button class="ww-btn" type="submit" [disabled]="busy()">{{ s.saveResponse }}</button>
        </form>
      }
      @if (v.status === 'open') {
        <form class="ww-form ww-card" data-ww-form="hcf-impairment-restoration" (ngSubmit)="restore(v)" (input)="banner.set(null)" (change)="banner.set(null)" aria-labelledby="imp-rest"><h2 id="imp-rest">{{ s.restore }}</h2>
          <label for="imp-at">{{ s.restoredAtLabel }}</label><input id="imp-at" name="at" type="datetime-local" [(ngModel)]="restoredAt" required />
          @if (err()['restoredAt'] || err()['occurredAt']) { <p class="ww-err" role="alert">{{ err()['restoredAt'] || err()['occurredAt'] }}</p> }
          <label for="imp-note">{{ s.testNote }}</label><textarea id="imp-note" name="note" [(ngModel)]="testNote" maxlength="2000"></textarea>
          <label for="imp-late">{{ s.lateReason }}</label><input id="imp-late" name="late" [(ngModel)]="restoreLate" maxlength="500" />
          <button class="ww-btn" type="submit" [disabled]="busy()">{{ s.saveRestoration }}</button>
        </form>
      }
      @if (v.status === 'restored') { <p class="ww-hint">{{ s.signHint }} <a [routerLink]="['/records/pack/hcf_impairment', v.id]">{{ s.record }}</a></p> }
      <section class="ww-card" aria-labelledby="imp-entries"><h2 id="imp-entries">{{ s.entries }}</h2>
        <ul>@for (e of v.entries; track e.id) { <li>{{ e.kind }} ({{ e.status }}), {{ e.occurredAt }}@if (e.fields['choice']) { : {{ resp(e.fields['choice']) }} }</li> }</ul>
      </section>
    } @else if (failed()) { <p class="ww-hint" role="alert">{{ c.notSaved }}</p> }
  `,
})
export class ImpairmentDetailPage implements OnInit {
  readonly s = s;
  readonly c = hcf.common;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly session = inject(Session);
  readonly id = this.route.snapshot.paramMap.get('id') ?? '';
  readonly view = signal<ImpView | null>(null);
  readonly failed = signal(false);
  readonly busy = signal(false);
  readonly err = signal<Record<string, string>>({});
  readonly banner = signal<string | null>(null);
  readonly me = computed(() => this.session.me()?.user.id ?? null);
  choice = '';
  responseAt = '';
  responseLate = '';
  correction = '';
  restoredAt = '';
  testNote = '';
  restoreLate = '';
  private op = uuidv7();
  elapsed = elapsedText;
  resp = responseText;

  ngOnInit(): void {
    this.load();
  }

  limitLine(v: ImpView): string { return fmt(s.limit, { h: String(v.limitHours) }); }

  internalLine(v: ImpView): string { return fmt(s.internalLimit, { h: String(v.internalLimitHours ?? ''), reason: v.fields['internal_limit_reason'] ?? this.c.dash }); }

  private load(): void {
    void this.api.get<ImpView>(`/healthcare/impairments/${this.id}`).then((v) => this.view.set(v), () => this.failed.set(true));
  }

  current(v: ImpView): ImpEntry | null { return currentResponse(v.entries); }

  respond(v: ImpView): void {
    const cur = this.current(v);
    const reasonErr = correctionReasonError(this.correction, cur);
    if (reasonErr) { this.err.set({ reason: reasonErr }); this.banner.set(null); return; }
    this.write(`/healthcare/impairments/${v.id}/responses`,
      responseBody({ choice: this.choice, me: this.me(), responseAt: this.responseAt, responseLate: this.responseLate, reason: this.correction }, cur));
  }

  restore(v: ImpView): void {
    this.write(`/healthcare/impairments/${v.id}/restoration`, {
      restoredAt: this.restoredAt ? new Date(this.restoredAt).toISOString() : null, testNote: this.testNote || null, lateReason: this.restoreLate || null, clientCapturedAt: null,
    });
  }

  private write(path: string, body: unknown): void {
    this.busy.set(true);
    this.err.set({});
    this.banner.set(null);
    void this.api.post<ImpView>(path, body, { 'X-Client-Operation-Id': this.op }).then(
      (v) => {
        // Run 15 K FX15-1: a recorded write empties the forms so a stale correction reason never rides on the next correction
        this.busy.set(false);
        this.view.set(v);
        this.choice = ''; this.responseAt = ''; this.responseLate = ''; this.correction = '';
        this.restoredAt = ''; this.testNote = ''; this.restoreLate = '';
        this.err.set({});
        this.banner.set(null);
        this.op = uuidv7();
      },
      (e: unknown) => {
        // the inputs are kept so the person can correct and resend (FX15-1 AC2); FX15-3 banner rule
        this.busy.set(false);
        const st = impairmentErrorState(e, this.c.notSaved);
        this.err.set(st.err);
        this.banner.set(st.banner);
        if (st.renewOp) this.op = uuidv7();
      });
  }
}
