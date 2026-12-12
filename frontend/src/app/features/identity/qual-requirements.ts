import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { StateBanner } from '../../shell/ui';
import { WoDialog } from '../work-orders/dialog';
import { OperationIds, Ref, Requirement, TypeRef, listOf, recordTypes, refs, sentence } from './r4-models';
import { r4 } from './r4-strings';

const SUBJECT_KINDS = ['asset_class', 'work_order_template', 'checklist_template', 'permit_template', 'record_type'];
const CHECK_ATS = ['assignment', 'signing'];

/** The subjects of one kind (record types by code, the rest by id). */
async function subjectsOf(api: Api, kind: string): Promise<Ref[]> {
  if (kind === 'asset_class') return refs(api, '/asset-classes/selectable');
  if (kind === 'work_order_template') return refs(api, '/checklists/work-order-templates');
  if (kind === 'checklist_template') return refs(api, '/checklists/templates');
  if (kind === 'permit_template') return refs(api, '/checklists/permit-templates');
  if (kind === 'record_type') return (await recordTypes(api)).map((t) => ({ id: t.code, name: t.name }));
  return [];
}

/** The names the screens show a requirement's subject by (the row's own name first, then the lookups, then the code). */
class SubjectNames {
  readonly classes = signal<Ref[]>([]);
  readonly types = signal<TypeRef[]>([]);
  constructor(api: Api) {
    void refs(api, '/asset-classes/selectable').then((l) => this.classes.set(l));
    void recordTypes(api).then((l) => this.types.set(l));
  }
  of(r: Requirement): string {
    if (r.subjectName) return r.subjectName;
    if (r.subjectKind === 'record_type') return this.types().find((t) => t.code === r.subjectCode)?.name ?? r.subjectCode ?? r4.common.dash;
    if (r.subjectKind === 'asset_class') return this.classes().find((c) => c.id === r.subjectId)?.name ?? r.subjectId ?? r4.common.dash;
    return r.subjectId ?? r.subjectCode ?? r4.common.dash;
  }
}

/**
 * scr-idn-qual-requirements (/admin/identity/qualification-requirements; PEN-30, K527, qualifications.view): the requirement rows with their
 * subject, qualification type, enforcement (Warn or Block) and state. "New requirement" needs qualifications.administer.
 */
@Component({
  selector: 'ww-qual-requirements',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/users">{{ c.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-mainaction">
        @if (canAdminister) { <a class="ww-btn ww-btn--primary" routerLink="/admin/identity/qualification-requirements/new">{{ s.newRequirement }}</a> }
        @else { <button type="button" class="ww-btn" disabled aria-describedby="qrq-new-why">{{ s.newRequirement }}</button><span class="ww-mainaction-why" id="qrq-new-why">{{ s.newWhy }}</span> }
      </div>
    </div>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (list.length === 0) { <div class="ww-empty"><h2>{{ s.none }}</h2><p>{{ s.noneBody }}</p></div> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.subject }}</th><th scope="col">{{ s.subjectKind }}</th><th scope="col">{{ s.type }}</th><th scope="col">{{ s.enforcement }}</th>
            <th scope="col">{{ s.checkAt }}</th><th scope="col">{{ c.status }}</th></tr></thead>
          <tbody>@for (r of list; track r.id) {
            <tr><td><a [routerLink]="['/admin/identity/qualification-requirements', r.id]">{{ names.of(r) }}</a></td><td>{{ kindText(r.subjectKind) }}</td><td>{{ r.typeName }}</td>
              <td>{{ enfText(r.enforcement) }}</td><td>{{ checkText(r.checkAt) }}</td><td>{{ r.retiredAt ? c.retired : c.active }}</td></tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class QualRequirementListPage implements OnInit {
  readonly s = r4.qrq;
  readonly c = r4.common;
  private readonly api = inject(Api);
  private readonly ops = new OperationIds(); // Run 9 R4: X-Client-Operation-Id per submit
  readonly canAdminister = inject(Session).can('qualifications.administer');
  readonly names = new SubjectNames(this.api);
  readonly rows = signal<Requirement[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  kindText = (k: string) => r4.qrq.subjectKinds[k] ?? k;
  enfText = (e: string) => r4.qrq.enforcements[e] ?? e;
  checkText = (a: string[] | null | undefined) => (a ?? []).map((x) => r4.qrq.checkAts[x] ?? x).join(', ') || r4.common.dash;

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.rows.set(listOf<Requirement>(await this.api.get<unknown>('/qualification-requirements')));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }
}

/**
 * scr-idn-qual-requirement (/admin/identity/qualification-requirements/new and /:id; PEN-30-AC2/AC4/AC6): the form (subject kind, subject,
 * qualification type, check points, enforcement Warn by default, reason). The subject and the type are fixed after creation (the server
 * refuses a change); Block needs a reason; a concurrent change answers the server's sentence. Retire (a reason) ends a requirement; there is
 * no delete. Writes need qualifications.administer.
 */
@Component({
  selector: 'ww-qual-requirement',
  imports: [RouterLink, StateBanner, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.qrq-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}.qrq-dialog .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/identity/qualification-requirements">{{ s.title }}</a></li>
      <li aria-current="page">{{ isNew ? s.newTitle : heading() }}</li></ol></nav>
    @if (loadError(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (isNew || current()) {
      <div class="ww-pagehead">
        <div><h1>{{ isNew ? s.newTitle : heading() }}</h1>@if (!isNew) { <p class="ww-sub">{{ s.fixedNote }}</p> }</div>
        @if (!isNew && canAdminister && !current()?.retiredAt) { <div class="qrq-acts"><button type="button" class="ww-btn ww-btn--danger" (click)="askRetire()">{{ c.retire }}</button></div> }
      </div>
      @if (notice(); as n) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ n }}</p></div> }
      @if (current()?.retiredAt) { <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><p>{{ s.retiredNote }}</p></div> }
      <div class="ww-card">
        @if (formError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
        <form data-ww-form="qualification-requirement" class="ww-form" (submit)="$event.preventDefault(); save()" novalidate>
          <div class="ww-field" [class.is-invalid]="err()['kind']"><label for="qrq-kind">{{ s.subjectKind }}</label>
            <select class="ww-select" id="qrq-kind" name="subjectKind" [disabled]="!isNew || readOnly()" aria-describedby="qrq-kind-h" (change)="setKind($any($event.target).value)">
              <option value="" [selected]="!kind()">{{ c.choose }}</option>
              @for (k of kinds; track k) { <option [value]="k" [selected]="kind() === k">{{ kindText(k) }}</option> }
            </select><span class="ww-hint" id="qrq-kind-h">{{ c.req }}</span>@if (err()['kind']) { <span class="ww-error">{{ err()['kind'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="err()['subject']"><label for="qrq-subject">{{ s.subject }}</label>
            <select class="ww-select" id="qrq-subject" name="subject" [disabled]="!isNew || readOnly()" aria-describedby="qrq-subject-h" (change)="subject.set($any($event.target).value)">
              <option value="" [selected]="!subject()">{{ s.chooseSubject }}</option>
              @for (x of subjectChoices(); track x.id) { <option [value]="x.id" [selected]="subject() === x.id">{{ x.name }}</option> }
            </select><span class="ww-hint" id="qrq-subject-h">{{ c.req }}</span>@if (err()['subject']) { <span class="ww-error">{{ err()['subject'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="err()['type']"><label for="qrq-type">{{ s.type }}</label>
            <select class="ww-select" id="qrq-type" name="qualificationTypeId" [disabled]="!isNew || readOnly()" aria-describedby="qrq-type-h" (change)="type.set($any($event.target).value)">
              <option value="" [selected]="!type()">{{ s.chooseType }}</option>
              @for (t of typeChoices(); track t.id) { <option [value]="t.id" [selected]="type() === t.id">{{ t.name }}</option> }
            </select><span class="ww-hint" id="qrq-type-h">{{ c.req }}</span>@if (err()['type']) { <span class="ww-error">{{ err()['type'] }}</span> }</div>
          <fieldset class="ww-field" [class.is-invalid]="err()['checkAt']" [disabled]="readOnly()"><legend>{{ s.checkAt }}</legend>
            @for (a of checkAts; track a) {
              <div class="ww-check"><input type="checkbox" [id]="'qrq-at-' + a" [value]="a" [checked]="checkAt().includes(a)" (change)="toggleAt(a, $any($event.target).checked)" />
                <label [for]="'qrq-at-' + a">{{ atText(a) }}</label></div>
            }
            @if (err()['checkAt']) { <span class="ww-error">{{ err()['checkAt'] }}</span> }</fieldset>
          <div class="ww-field"><label for="qrq-enf">{{ s.enforcement }}</label>
            <select class="ww-select" id="qrq-enf" name="enforcement" [disabled]="readOnly()" (change)="enforcement.set($any($event.target).value)">
              <option value="warn" [selected]="enforcement() === 'warn'">{{ enfText('warn') }}</option>
              <option value="block" [selected]="enforcement() === 'block'">{{ enfText('block') }}</option>
            </select></div>
          <div class="ww-field" [class.is-invalid]="err()['reason']"><label for="qrq-reason">{{ c.reason }}</label>
            <textarea class="ww-textarea" id="qrq-reason" name="reason" rows="3" maxlength="1000" [disabled]="readOnly()" aria-describedby="qrq-reason-h" [value]="reason()"
              (input)="reason.set($any($event.target).value)"></textarea>
            <span class="ww-hint" id="qrq-reason-h">{{ s.reasonHint }}</span>
            @if (err()['reason']) { <span class="ww-error" role="alert">{{ err()['reason'] }}</span> }</div>
          @if (!readOnly()) {
            <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? c.saving : (isNew ? s.create : s.save) }}</button></div>
          }
        </form>
      </div>
      @if (asking()) {
        <ww-wo-dialog [heading]="s.retireTitle" [intro]="c.retireIntro" (dismissed)="dismiss()">
          <form data-ww-form="qualification-requirement-retire" class="ww-form qrq-dialog" (submit)="$event.preventDefault(); retire()" novalidate>
            @if (dialogError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
            <div class="ww-field"><label for="qrq-r-reason">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="qrq-r-reason" name="reason" rows="3" maxlength="1000" [value]="retireReason()" (input)="retireReason.set($any($event.target).value)"></textarea></div>
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss()">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ c.retire }}</button></div>
          </form>
        </ww-wo-dialog>
      }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class QualRequirementPage implements OnInit {
  readonly s = r4.qrq;
  readonly c = r4.common;
  readonly kinds = SUBJECT_KINDS;
  readonly checkAts = CHECK_ATS;
  private readonly api = inject(Api);
  private readonly ops = new OperationIds(); // Run 9 R4: X-Client-Operation-Id per submit
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  private readonly dirty = inject(DirtyTracker);
  readonly canAdminister = inject(Session).can('qualifications.administer');
  readonly names = new SubjectNames(this.api);
  isNew = false;
  private id = '';
  readonly current = signal<Requirement | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly formError = signal<string | null>(null);
  readonly dialogError = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  readonly busy = signal(false);
  readonly asking = signal(false);
  readonly err = signal<Record<string, string>>({});
  readonly kind = signal('');
  readonly subject = signal('');
  readonly type = signal('');
  readonly checkAt = signal<string[]>([...CHECK_ATS]);
  readonly enforcement = signal('warn');
  readonly reason = signal('');
  readonly retireReason = signal('');
  readonly subjects = signal<Ref[]>([]);
  readonly types = signal<{ id: string; name: string; status?: string }[]>([]);
  readonly readOnly = computed(() => !this.canAdminister || !!this.current()?.retiredAt);
  /** The current subject stays a choice even when the lookup does not list it (a retired class, a type the person cannot read). */
  readonly subjectChoices = computed(() => {
    const r = this.current();
    const list = this.subjects();
    if (!r || list.some((x) => x.id === this.subject())) return list;
    return [...list, { id: this.subject(), name: this.names.of(r) }];
  });
  readonly typeChoices = computed(() => {
    const r = this.current();
    const list = this.types().filter((t) => !t.status || t.status === 'active' || t.id === this.type());
    if (!r || list.some((t) => t.id === this.type())) return list;
    return [...list, { id: r.qualificationTypeId, name: r.typeName }];
  });
  heading = () => {
    const r = this.current();
    return r ? `${r.typeName}: ${this.names.of(r)}` : '';
  };
  kindText = (k: string) => r4.qrq.subjectKinds[k] ?? k;
  enfText = (e: string) => r4.qrq.enforcements[e] ?? e;
  atText = (a: string) => r4.qrq.checkAts[a] ?? a;

  ngOnInit(): void {
    void this.api.get<unknown>('/qualification-types').then((b) => this.types.set(listOf<{ id: string; name: string; status?: string }>(b)), () => this.types.set([]));
    const sub = this.route.paramMap.subscribe((p) => {
      const id = p.get('id');
      this.isNew = !id || id === 'new';
      this.id = id ?? '';
      if (!this.isNew) void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      const r = await this.api.get<Requirement>(`/qualification-requirements/${this.id}`);
      this.current.set(r);
      this.kind.set(r.subjectKind);
      this.subject.set((r.subjectKind === 'record_type' ? r.subjectCode : r.subjectId) ?? '');
      this.type.set(r.qualificationTypeId);
      this.checkAt.set([...(r.checkAt ?? [])]);
      this.enforcement.set(r.enforcement);
      this.reason.set('');
      void subjectsOf(this.api, r.subjectKind).then((l) => this.subjects.set(l));
    } catch (e) {
      this.loadError.set(e as ApiError);
    }
  }

  setKind(k: string): void {
    this.kind.set(k);
    this.subject.set('');
    this.subjects.set([]);
    if (k) void subjectsOf(this.api, k).then((l) => this.kind() === k && this.subjects.set(l));
  }

  toggleAt(a: string, on: boolean): void {
    this.checkAt.update((l) => (on ? [...new Set([...l, a])] : l.filter((x) => x !== a)));
  }

  async save(): Promise<void> {
    if (this.busy() || this.readOnly()) return;
    const e: Record<string, string> = {};
    if (this.isNew) {
      if (!this.kind()) e['kind'] = this.s.subjectKindRequired;
      if (!this.subject()) e['subject'] = this.s.subjectRequired;
      if (!this.type()) e['type'] = this.s.typeRequired;
    }
    if (!this.checkAt().length) e['checkAt'] = this.s.checkAtRequired;
    const reason = this.reason().trim();
    const flipsToBlock = this.enforcement() === 'block' && (this.isNew || this.current()?.enforcement !== 'block');
    if (flipsToBlock && reason.length < 3) e['reason'] = this.s.blockReason;
    this.err.set(e);
    if (Object.keys(e).length) return;
    const r = this.current();
    const recordType = this.kind() === 'record_type';
    const body = {
      subjectKind: this.kind(), subjectId: recordType ? null : this.subject() || null, subjectCode: recordType ? this.subject() || null : null,
      qualificationTypeId: this.type() || null, scopeKind: r?.scopeKind ?? null, scopeRefId: r?.scopeRefId ?? null, scopeRevision: r?.scopeRevision ?? null,
      roleCode: r?.roleCode ?? null, slotCode: r?.slotCode ?? null, checkAt: this.checkAt(), enforcement: this.enforcement(), reason: reason || null,
      rowVersion: r?.rowVersion ?? null,
    };
    this.busy.set(true);
    this.formError.set(null);
    this.notice.set(null);
    try {
      if (r) {
        await this.ops.run('requirement-edit', (h) => this.api.put(`/qualification-requirements/${r.id}`, body, h));
        this.dirty.clear('qualification-requirement');
        this.notice.set(this.s.saved);
        await this.load();
      } else {
        const made = await this.ops.run('requirement-new', (h) => this.api.post<Requirement>('/qualification-requirements', body, h));
        this.dirty.clear('qualification-requirement');
        if (made?.id) await this.router.navigate(['/admin/identity/qualification-requirements', made.id], { replaceUrl: true });
        this.notice.set(this.s.created);
      }
    } catch (x) {
      const ex = x as ApiError;
      const fe = ex instanceof ApiError ? ex.fieldErrors() : {};
      if (Object.keys(fe).length && !ex.problem?.detail) this.err.set(fe);
      this.formError.set(sentence(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  askRetire(): void {
    this.dialogError.set(null);
    this.retireReason.set('');
    this.asking.set(true);
  }

  dismiss(): void {
    this.dirty.clear('qualification-requirement-retire');
    this.asking.set(false);
  }

  /** The server asks for the reason (its sentence is shown in the dialog when it is missing or short). */
  async retire(): Promise<void> {
    const r = this.current();
    if (!r || this.busy()) return;
    this.busy.set(true);
    this.dialogError.set(null);
    try {
      await this.ops.run('requirement-retire', (h) => this.api.post(`/qualification-requirements/${r.id}/retire`, { reason: this.retireReason().trim() || null }, h));
      this.dismiss();
      this.notice.set(this.s.retired);
      await this.load();
    } catch (x) {
      this.dialogError.set(sentence(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
