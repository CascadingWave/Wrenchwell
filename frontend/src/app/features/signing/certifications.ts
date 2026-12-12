import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { sg } from '../../core/strings/signing';
import { DirtyTracker } from '../../shell/dirty';
import { StateBanner } from '../../shell/ui';
import { when } from '../records/common';
import { WoDialog } from '../work-orders/dialog';
import { keepsOperation, operationReused } from '../pack-records/pack-models';
import { uuidv7 } from '../work-orders/client-id';
import { Certification, listOf, prefix12, sentence } from './sig-models';

const OUTCOMES = ['certified', 'repair_unnecessary', 'not_certified'];
const outcomeText = (o: string) => sg.outcomes[o] ?? o;
const typeText = (c: Certification) => c.certificationTypeLabel ?? c.certificationTypeCode;
const supersedesOf = (c: Certification) => c.supersedesId ?? c.supersedesCertificationId ?? null;

/** The effective certification of each subject and type: the API's flag, else the latest one not superseded by another. */
function effectiveIds(list: Certification[]): Set<string> {
  const out = new Set<string>();
  const superseded = new Set(list.map(supersedesOf).filter((x): x is string => !!x));
  const latest = new Map<string, Certification>();
  for (const c of list) {
    if (c.effective !== undefined) {
      if (c.effective) out.add(c.id);
      continue;
    }
    if (superseded.has(c.id)) continue;
    const key = `${c.certificationTypeCode}|${c.subjectType}|${c.subjectId}`;
    const was = latest.get(key);
    if (!was || was.certifiedAt < c.certifiedAt) latest.set(key, c);
  }
  for (const c of latest.values()) out.add(c.id);
  return out;
}

interface AssetRef {
  id: string;
  name: string;
  tag: string;
}

/** Subject names for rows the API sends without one (assets, read by id when the person can view assets). */
class SubjectNames {
  readonly names = signal<Map<string, string>>(new Map());
  constructor(private readonly api: Api, private readonly can: boolean) {}
  label(c: Certification): string {
    return c.subjectLabel ?? this.names().get(c.subjectId) ?? c.subjectId;
  }
  fill(list: Certification[]): void {
    if (!this.can) return;
    const ids = [...new Set(list.filter((c) => !c.subjectLabel && c.subjectType === 'asset').map((c) => c.subjectId))].slice(0, 50);
    for (const id of ids) {
      void this.api.get<AssetRef>(`/assets/${id}`).then((a) => {
        const next = new Map(this.names());
        next.set(id, a.tag ? `${a.name} (${a.tag})` : a.name);
        this.names.set(next);
      }, () => undefined);
    }
  }
}

/**
 * scr-cert-list (/records/certifications; PEN-28-AC1, D12, K525 pack_records.view): type, subject, outcome, certifier, time and whether it is
 * the effective one; each row opens its detail. "New certification" (pack_records.sign) opens the signing dialog: type, subject type, subject,
 * outcome, reason, password and the authenticator code (Part 11 style level), posted with an X-Client-Operation-Id.
 */
@Component({
  selector: 'ww-cert-list',
  imports: [RouterLink, StateBanner, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.ct-subject{display:flex;flex-direction:column}.ct-subject > .ct-type{order:-1}
    .ct-dialog .ww-input,.ct-dialog .ww-select,.ct-dialog .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/records/pack">{{ s.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-mainaction">
        @if (canSign) { <button type="button" class="ww-btn ww-btn--primary" (click)="openNew()">{{ s.newCert }}</button> }
        @else { <button type="button" class="ww-btn" disabled aria-describedby="ct-new-why">{{ s.newCert }}</button><span class="ww-mainaction-why" id="ct-new-why">{{ s.newWhy }}</span> }
      </div>
    </div>
    @if (notice(); as n) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ n }}</p></div> }
    @if (caution(); as n) { <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><p>{{ n }}</p></div> }
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (list.length === 0) { <div class="ww-empty"><h2>{{ s.none }}</h2><p>{{ s.noneBody }}</p></div> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.type }}</th><th scope="col">{{ s.subject }}</th><th scope="col">{{ s.outcome }}</th><th scope="col">{{ s.certifier }}</th>
            <th scope="col">{{ s.at }}</th><th scope="col">{{ s.standing }}</th></tr></thead>
          <tbody>@for (c of list; track c.id) {
            <tr><td><a [routerLink]="['/records/certifications', c.id]">{{ type(c) }}</a></td><td>{{ subjects.label(c) }}</td><td>{{ outcome(c.outcome) }}</td>
              <td>{{ c.certifierName ?? k.dash }}</td><td><time [attr.datetime]="c.certifiedAt">{{ whenOf(c.certifiedAt) }}</time></td>
              <td>{{ effective().has(c.id) ? s.effective : s.superseded }}</td></tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ k.loading }}</div> }

    @if (asking()) {
      <ww-wo-dialog [heading]="s.newTitle" [intro]="s.newIntro" (dismissed)="dismiss()">
        <form data-ww-form="certification" class="ww-form ct-dialog" (submit)="$event.preventDefault(); certify()" novalidate>
          @if (dialogError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
          <div class="ww-field" [class.is-invalid]="err()['type']"><label for="ct-type">{{ s.type }} <span class="ww-req">{{ k.req }}</span></label>
            <select class="ww-select" id="ct-type" name="certificationTypeCode" (change)="certType.set($any($event.target).value)">
              <option value="" [selected]="!certType()">{{ s.chooseType }}</option>
              @for (t of certTypes(); track t.code) { <option [value]="t.code" [selected]="certType() === t.code">{{ t.label }}</option> }
            </select>@if (err()['type']) { <span class="ww-error">{{ err()['type'] }}</span> }</div>
          <div class="ct-subject">
            <div class="ww-field">
              @if (subjectType() === 'pack_record') {
                <label for="ct-subject">{{ s.subject }}</label>
                <input class="ww-input" id="ct-subject" name="subjectId" type="text" [attr.placeholder]="s.recordId" [value]="subject()" (input)="subject.set($any($event.target).value)" />
              } @else {
                <label for="ct-subject">{{ s.subject }}</label>
                <select class="ww-select" id="ct-subject" name="subjectId" (change)="subject.set($any($event.target).value)">
                  <option value="" [selected]="!subject()">{{ s.chooseSubject }}</option>
                  @for (a of assets(); track a.id) { <option [value]="a.id" [selected]="subject() === a.id">{{ a.name }} ({{ a.tag }})</option> }
                </select>
              }
            </div>
            <div class="ww-field ct-type"><label for="ct-subject-type">{{ s.subjectType }} <span class="ww-req">{{ k.req }}</span></label>
              <select class="ww-select" id="ct-subject-type" name="subjectType" (change)="subjectType.set($any($event.target).value)">
                <option value="" [selected]="!subjectType()">{{ s.chooseSubjectType }}</option>
                <option value="asset" [selected]="subjectType() === 'asset'">{{ s.asset }}</option>
                <option value="pack_record" [selected]="subjectType() === 'pack_record'">{{ s.pack_record }}</option>
              </select></div>
          </div>
          <div class="ww-field" [class.is-invalid]="err()['outcome']"><label for="ct-outcome">{{ s.outcome }} <span class="ww-req">{{ k.req }}</span></label>
            <select class="ww-select" id="ct-outcome" name="outcome" (change)="outcomeCode.set($any($event.target).value)">
              <option value="" [selected]="!outcomeCode()">{{ s.outcome }}</option>
              @for (o of outcomes; track o) { <option [value]="o" [selected]="outcomeCode() === o">{{ outcome(o) }}</option> }
            </select>@if (err()['outcome']) { <span class="ww-error">{{ err()['outcome'] }}</span> }</div>
          <div class="ww-field"><label for="ct-reason">{{ s.reason }} <span class="ww-req">{{ k.req }}</span></label>
            <textarea class="ww-textarea" id="ct-reason" name="reason" rows="3" maxlength="2000" [value]="reason()" (input)="reason.set($any($event.target).value)"></textarea></div>
          <div class="ww-field" [class.is-invalid]="err()['password']"><label for="ct-password">{{ s.password }} <span class="ww-req">{{ k.req }}</span></label>
            <input class="ww-input" id="ct-password" name="password" type="password" autocomplete="current-password" [value]="password()" (input)="password.set($any($event.target).value)" />
            @if (err()['password']) { <span class="ww-error">{{ err()['password'] }}</span> }</div>
          <div class="ww-field"><label for="ct-code">{{ s.code }} <span class="ww-req">{{ k.opt }}</span></label>
            <input class="ww-input" id="ct-code" name="secondFactorCode" type="text" inputmode="numeric" autocomplete="one-time-code" maxlength="6" aria-describedby="ct-code-h"
              [value]="code()" (input)="code.set($any($event.target).value)" /><span class="ww-hint" id="ct-code-h">{{ s.codeHint }}</span></div>
          <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss()">{{ k.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.sign }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class CertListPage implements OnInit {
  readonly s = sg.cert;
  readonly k = sg.common;
  readonly outcomes = OUTCOMES;
  private readonly api = inject(Api);
  private readonly dirty = inject(DirtyTracker);
  readonly session = inject(Session);
  readonly canSign = this.session.can('pack_records.sign');
  readonly subjects = new SubjectNames(this.api, this.session.can('assets.view'));
  readonly rows = signal<Certification[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);
  /** Run 9 R4-FIX2 K650 (b): the sentence after the operation-id-reused 422 (check the reloaded list). */
  readonly caution = signal<string | null>(null);
  readonly effective = computed(() => effectiveIds(this.rows() ?? []));
  readonly asking = signal(false);
  readonly dialogError = signal<string | null>(null);
  readonly busy = signal(false);
  readonly err = signal<Record<string, string>>({});
  readonly listTypes = signal<{ code: string; label: string }[]>([]);
  readonly assets = signal<AssetRef[]>([]);
  readonly certType = signal('');
  readonly subjectType = signal('');
  readonly subject = signal('');
  readonly outcomeCode = signal('');
  readonly reason = signal('');
  readonly password = signal('');
  readonly code = signal('');
  // Run 9 R3-FIX2 Z1 (RS signatures): one id per certification operation: kept for the retry after an answer that is not definitive (status
  // 0, timeout, 5xx; the server may have recorded it); new after a success, a definitive refusal (4xx) or a new opening of the dialog
  private op = uuidv7();
  /** The certification types: the configured list, and any type already used by a row. */
  readonly certTypes = computed(() => {
    const out = new Map<string, string>();
    for (const t of this.listTypes()) out.set(t.code, t.label);
    for (const c of this.rows() ?? []) if (!out.has(c.certificationTypeCode)) out.set(c.certificationTypeCode, typeText(c));
    return [...out].map(([code, label]) => ({ code, label }));
  });
  type = typeText;
  outcome = outcomeText;
  whenOf = (v: string) => when(v);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const list = listOf<Certification>(await this.api.get<unknown>('/certifications'));
      list.sort((a, b) => (a.certifiedAt < b.certifiedAt ? 1 : a.certifiedAt > b.certifiedAt ? -1 : 0));
      this.rows.set(list);
      this.subjects.fill(list);
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }

  openNew(): void {
    this.caution.set(null);
    this.dialogError.set(null);
    this.err.set({});
    this.certType.set('');
    this.subjectType.set('');
    this.subject.set('');
    this.outcomeCode.set('');
    this.reason.set('');
    this.password.set('');
    this.code.set('');
    this.op = uuidv7();
    this.asking.set(true);
    if (this.session.can('configuration.view')) {
      void this.api.get<unknown>('/config/lists').then((b) => {
        const list = listOf<{ name: string; values: { code: string; label: string; active?: boolean }[] }>(b).find((l) => l.name === 'Certification type');
        this.listTypes.set((list?.values ?? []).filter((v) => v.active !== false).map((v) => ({ code: v.code, label: v.label })));
      }, () => undefined);
    }
    // the subject picker: the assets the person can see (the API answers within their sites; none when they cannot view assets)
    void this.api.get<unknown>('/assets', { page: 1, pageSize: 200 }).then((b) => this.assets.set(listOf<AssetRef>(b)), () => undefined);
  }

  dismiss(): void {
    this.dirty.clear('certification');
    this.password.set('');
    this.code.set('');
    this.asking.set(false);
  }

  async certify(): Promise<void> {
    const e: Record<string, string> = {};
    if (!this.certType()) e['type'] = this.s.typeRequired;
    if (!this.outcomeCode()) e['outcome'] = this.s.outcomeRequired;
    if (!this.password()) e['password'] = this.s.passwordRequired;
    this.err.set(e);
    if (Object.keys(e).length || this.busy()) return;
    this.busy.set(true);
    this.dialogError.set(null);
    try {
      await this.api.post('/certifications', {
        certificationTypeCode: this.certType(), subjectType: this.subjectType() || null, subjectId: this.subject().trim() || null, outcome: this.outcomeCode(),
        reason: this.reason().trim(), password: this.password(), secondFactorCode: this.code().trim() || null,
      }, { 'X-Client-Operation-Id': this.op });
      this.op = uuidv7();
      this.dismiss();
      this.notice.set(this.s.recorded);
      await this.load();
    } catch (x) {
      if (!keepsOperation(x)) this.op = uuidv7();
      // Run 9 R4-FIX2 K650 (b): the operation id was already used for a different request (a retry with a changed body after an answer that
      // was not definitive): the first attempt may have been recorded, so the dialog closes, the list is read again and the person is told
      if (operationReused(x)) {
        this.dismiss();
        this.notice.set(null);
        this.caution.set(this.s.reusedCheck);
        await this.load();
        return;
      }
      this.dialogError.set(sentence(x, this.k.failed));
    } finally {
      this.busy.set(false);
    }
  }
}

/**
 * scr-cert-detail (/records/certifications/:id; PEN-28-AC1/AC4, pack_records.view): the fields, the signature block (printed name, meaning,
 * record version, algorithm, hash prefix, time) and whether it is the effective certification. Append-only: no edit or delete.
 */
@Component({
  selector: 'ww-cert-detail',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/records/certifications">{{ s.title }}</a></li><li aria-current="page">{{ cert() ? type(cert()!) : '' }}</li></ol></nav>
    @if (loadError(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (cert(); as c) {
      <div class="ww-pagehead"><div><h1>{{ type(c) }}</h1><p class="ww-sub">{{ subjects.label(c) }}</p></div></div>
      <div class="ww-card"><dl class="ww-kv">
        <dt>{{ s.type }}</dt><dd>{{ type(c) }}</dd>
        <dt>{{ s.subject }}</dt><dd>{{ subjects.label(c) }}</dd>
        <dt>{{ s.outcome }}</dt><dd>{{ outcome(c.outcome) }}</dd>
        <dt>{{ s.reason }}</dt><dd>{{ c.reason }}</dd>
        <dt>{{ s.certifier }}</dt><dd>{{ c.certifierName ?? k.dash }}</dd>
        <dt>{{ s.at }}</dt><dd><time [attr.datetime]="c.certifiedAt">{{ whenOf(c.certifiedAt) }}</time></dd>
        <dt>{{ s.standing }}</dt><dd> <span class="ww-chip" [class.ww-chip--success]="isEffective()"> {{ isEffective() ? s.effective : s.superseded }} </span> </dd>
        @if (supersedes(c); as sup) { <dt>{{ s.supersedes }}</dt><dd><a [routerLink]="['/records/certifications', sup]">{{ sup }}</a></dd> }
      </dl></div>
      @if (c.signature; as g) {
        <div class="ww-card"><h2>{{ s.signature }}</h2><dl class="ww-kv">
          <dt>{{ s.signer }}</dt><dd>{{ g.signerName }}</dd>
          <dt>{{ s.meaning }}</dt><dd>{{ g.meaningLabel ?? g.meaning ?? k.dash }}</dd>
          <dt>{{ s.version }}</dt><dd>{{ g.recordVersion }}</dd>
          <dt>{{ s.hashAlg }}</dt><dd><code>{{ g.hashAlg }}</code></dd>
          <dt>{{ s.hash }}</dt><dd><code>{{ prefix(g.hashPrefix) }}</code></dd>
          <dt>{{ s.signedAt }}</dt><dd><time [attr.datetime]="g.signedAt">{{ whenOf(g.signedAt) }}</time></dd>
        </dl>
        @if (canAudit) { <p><a [routerLink]="['/audit/signatures/record', g.id]">{{ s.verifyLink }}</a></p> }</div>
      }
    } @else { <div class="ww-loading" role="status">{{ k.loading }}</div> }
  `,
})
export class CertDetailPage implements OnInit {
  readonly s = sg.cert;
  readonly k = sg.common;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly destroyRef = inject(DestroyRef);
  readonly session = inject(Session);
  readonly canAudit = this.session.can('audit.view');
  readonly subjects = new SubjectNames(this.api, this.session.can('assets.view'));
  readonly cert = signal<Certification | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly siblings = signal<Certification[] | null>(null);
  readonly isEffective = computed(() => {
    const c = this.cert();
    if (!c) return false;
    if (c.effective !== undefined) return c.effective;
    return effectiveIds(this.siblings() ?? [c]).has(c.id);
  });
  private id = '';
  type = typeText;
  outcome = outcomeText;
  supersedes = supersedesOf;
  prefix = prefix12;
  whenOf = (v: string) => when(v);

  ngOnInit(): void {
    const sub = this.route.paramMap.subscribe((p) => {
      this.id = p.get('id') ?? '';
      void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      const c = await this.api.get<Certification>(`/certifications/${this.id}`);
      this.cert.set(c);
      this.subjects.fill([c]);
      if (c.effective === undefined) {
        const all = listOf<Certification>(await this.api.get<unknown>('/certifications/for-subject', { subjectType: c.subjectType, subjectId: c.subjectId }));
        this.siblings.set(all.filter((x) => x.certificationTypeCode === c.certificationTypeCode));
      }
    } catch (e) {
      this.loadError.set(e as ApiError);
    }
  }
}
