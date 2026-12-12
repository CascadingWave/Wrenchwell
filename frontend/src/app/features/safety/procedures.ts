import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { saf } from '../../core/strings/safety';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { EmptyState } from '../../shell/table/empty-state';
import { ListFoot } from '../../shell/table/list-foot';
import { StatusBadge } from '../../shell/table/status-badge';
import { WoDialog } from '../work-orders/dialog';
import { itemsOf, keepsOperation, messageOf, operationId } from '../pack-records/pack-models';
import { PackNoticeComponent } from './pack-notice';
import { SafetyNav } from './safety-nav';
import { NOTICE_CODE, PROCEDURE_KIND, ProcedureRow, mapFieldErrors } from './safety-models';

const FORM_KEY = 'procedure-new';
const SERVER_FIELDS: Record<string, string> = { title: 'title', identifier: 'identifier', siteId: 'siteId', form: 'form', intendedUse: 'intendedUse', file: 'file', kind: 'identifier' };

/**
 * Run 12 R1e (SAF-16; spec R1 section 6): scr-saf-procedures (/safety/procedures, documents.view). The applicability notice, then the
 * procedures of the organization: identifier, title, current revision with its effective date, status; New procedure (documents.create and
 * pack_records.create) opens the create form (structured, or attached with the procedure file) and opens the new draft. The covered assets
 * are listed on the detail (the list answer carries no count, F633).
 */
@Component({
  selector: 'ww-safety-procedures',
  imports: [RouterLink, StateBanner, EmptyState, ListFoot, StatusBadge, WoDialog, PackNoticeComponent, SafetyNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ p.procedures }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ p.procedures }}</h1><p class="ww-sub">{{ p.proceduresIntro }}</p></div>
      @if (canCreate) { <button type="button" class="ww-btn ww-btn--primary" (click)="openNew()">{{ s.newProcedure }}</button> }
      @else { <span class="ww-hint">{{ s.newWhy }}</span> }</div>
    <ww-safety-nav />
    <ww-pack-notice [noticeCode]="notice" />
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (!list.length) { <ww-empty-state [title]="p.empty" [body]="p.emptyBody" /> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.identifier }}</th><th scope="col">{{ s.title }}</th><th scope="col">{{ s.current }}</th><th scope="col">{{ s.effective }}</th><th scope="col">{{ s.status }}</th></tr></thead>
          <tbody>@for (r of list; track r.id) {
            <tr><td><a class="ww-rec" [routerLink]="['/safety/procedures', r.id]">{{ r.identifier }}</a></td><td>{{ r.title }}</td>
              <td>{{ r.currentRevisionNo ?? s.none }}</td><td>{{ r.effectiveDate ?? c.dash }}</td>
              <td><ww-status-badge [label]="statusLabel(r.status)" [tone]="r.status === 'approved' ? 'success' : r.status === 'draft' ? 'info' : 'neutral'" /></td></tr>
          }</tbody></table></div>
        <ww-list-foot [shown]="list.length" [total]="list.length" [noun]="s.noun" [showZone]="false" />
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }

    @if (creating()) {
      <ww-wo-dialog [heading]="n.title" [intro]="n.intro" (dismissed)="close()">
        <form [attr.data-ww-form]="formKey" class="ww-form" (submit)="$event.preventDefault(); create()" novalidate>
          @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ n.failed }}</h2><p>{{ f }}</p></div></div> }
          <div class="ww-field" [class.is-invalid]="err()['identifier']"><label for="pn-id">{{ n.identifier }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="pn-id" name="identifier" maxlength="40" aria-describedby="pn-id-h pn-id-e" [value]="identifier()" [attr.aria-invalid]="err()['identifier'] ? 'true' : null" (input)="identifier.set($any($event.target).value)" />
            <span class="ww-hint" id="pn-id-h">{{ n.identifierHint }}</span>@if (err()['identifier']) { <span class="ww-error" id="pn-id-e">{{ err()['identifier'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="err()['title']"><label for="pn-title">{{ n.titleField }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="pn-title" name="title" maxlength="200" [value]="title()" [attr.aria-invalid]="err()['title'] ? 'true' : null" [attr.aria-describedby]="err()['title'] ? 'pn-title-e' : null" (input)="title.set($any($event.target).value)" />
            @if (err()['title']) { <span class="ww-error" id="pn-title-e">{{ err()['title'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="err()['siteId']"><label for="pn-site">{{ n.site }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="pn-site" name="siteId" [attr.aria-invalid]="err()['siteId'] ? 'true' : null" [attr.aria-describedby]="err()['siteId'] ? 'pn-site-e' : null" (change)="siteId.set($any($event.target).value)">
              <option value="" [selected]="!siteId()">{{ c.choose }}</option>
              @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="siteId() === x.id">{{ x.name }}</option> }
            </select>@if (err()['siteId']) { <span class="ww-error" id="pn-site-e">{{ err()['siteId'] }}</span> }</div>
          <fieldset class="ww-fieldset"><legend>{{ n.form }}</legend>
            <div class="ww-check"><input type="radio" id="pn-form-s" name="form" value="structured" [checked]="form() === 'structured'" (change)="form.set('structured')" /><label for="pn-form-s">{{ n.structured }}</label></div>
            <div class="ww-check"><input type="radio" id="pn-form-a" name="form" value="attached" [checked]="form() === 'attached'" (change)="form.set('attached')" /><label for="pn-form-a">{{ n.attached }}</label></div>
            @if (err()['form']) { <span class="ww-error">{{ err()['form'] }}</span> }
          </fieldset>
          @if (form() === 'attached') {
            <div class="ww-field" [class.is-invalid]="err()['file']"><label for="pn-file">{{ n.file }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="pn-file" name="file" type="file" [attr.aria-invalid]="err()['file'] ? 'true' : null" [attr.aria-describedby]="err()['file'] ? 'pn-file-e' : null" (change)="pick($event)" />
              @if (err()['file']) { <span class="ww-error" id="pn-file-e">{{ err()['file'] }}</span> }</div>
          }
          <div class="ww-field" [class.is-invalid]="err()['intendedUse']"><label for="pn-use">{{ n.intendedUse }} <span class="ww-req">{{ c.opt }}</span></label>
            <textarea class="ww-textarea" id="pn-use" name="intendedUse" rows="3" maxlength="400" [value]="intendedUse()" [attr.aria-invalid]="err()['intendedUse'] ? 'true' : null" (input)="intendedUse.set($any($event.target).value)"></textarea>
            @if (err()['intendedUse']) { <span class="ww-error">{{ err()['intendedUse'] }}</span> }</div>
          <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="close()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? c.saving : n.create }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class ProcedureListPage implements OnInit {
  readonly p = saf.pages;
  readonly s = saf.list;
  readonly n = saf.create;
  readonly c = saf.common;
  readonly notice = NOTICE_CODE;
  readonly formKey = FORM_KEY;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  readonly canCreate = this.session.can('documents.create') && this.session.can('pack_records.create');
  readonly rows = signal<ProcedureRow[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly creating = signal(false);
  readonly identifier = signal('');
  readonly title = signal('');
  readonly siteId = signal('');
  readonly form = signal<'structured' | 'attached'>('structured');
  readonly intendedUse = signal('');
  readonly file = signal<File | null>(null);
  readonly err = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  /** One create attempt keeps its operation id for the retry of an answer that was not definitive; a refusal or a new opening gets a new one. */
  private op = operationId();
  statusLabel = (st: string) => this.s.statuses[st] ?? st;

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.rows.set(itemsOf<ProcedureRow>(await this.api.get<unknown>('/procedures')));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }

  openNew(): void {
    this.identifier.set('');
    this.title.set('');
    this.intendedUse.set('');
    this.form.set('structured');
    this.file.set(null);
    const own = this.sites();
    this.siteId.set(this.session.siteId() || (own.length === 1 ? own[0].id : ''));
    this.err.set({});
    this.failure.set(null);
    this.op = operationId();
    this.creating.set(true);
  }

  close(): void {
    this.dirty.clear(FORM_KEY);
    this.creating.set(false);
  }

  pick(e: Event): void {
    this.file.set((e.target as HTMLInputElement).files?.[0] ?? null);
  }

  async create(): Promise<void> {
    const e: Record<string, string> = {};
    if (!this.identifier().trim()) e['identifier'] = this.n.identifierRequired;
    if (!this.title().trim()) e['title'] = this.n.titleRequired;
    if (!this.siteId()) e['siteId'] = this.n.siteRequired;
    if (this.form() === 'attached' && !this.file()) e['file'] = this.n.fileRequired;
    this.err.set(e);
    if (Object.keys(e).length) {
      setTimeout(() => (document.querySelector(`form[data-ww-form="${FORM_KEY}"] [aria-invalid="true"]`) as HTMLElement | null)?.focus());
      return;
    }
    if (this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    const fields = { title: this.title().trim(), identifier: this.identifier().trim(), kind: PROCEDURE_KIND, form: this.form(), siteId: this.siteId(), intendedUse: this.intendedUse().trim() || null };
    let body: unknown = fields;
    if (this.form() === 'attached') {
      const fd = new FormData();
      for (const [k, v] of Object.entries(fields)) if (v !== null) fd.append(k, v);
      fd.append('file', this.file()!);
      body = fd;
    }
    try {
      const made = await this.api.post<{ id: string; identifier?: string }>('/procedures', body, { 'X-Client-Operation-Id': this.op });
      this.op = operationId();
      this.dirty.clear(FORM_KEY);
      this.creating.set(false);
      this.saved.saved(fmt(this.n.created, { identifier: made.identifier ?? fields.identifier }));
      await this.router.navigate(['/safety/procedures', made.id]);
    } catch (x) {
      if (!keepsOperation(x)) this.op = operationId();
      // the entries stay in the form; each refused field shows under its own input
      const fe = mapFieldErrors(x, SERVER_FIELDS);
      if (Object.keys(fe).length) this.err.set(fe);
      this.failure.set(keepsOperation(x) ? this.c.notSaved : messageOf(x, this.n.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
