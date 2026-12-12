import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { saf } from '../../core/strings/safety';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { EmptyState } from '../../shell/table/empty-state';
import { ExactPipe, FriendlyPipe, friendly } from '../../shell/when';
import { WoDialog } from '../work-orders/dialog';
import { itemsOf, keepsOperation, messageOf, operationId } from '../pack-records/pack-models';
import { Person, RoleTemplate, TrainingRecord, mapFieldErrors, readPeople } from './safety-models';

/**
 * Run 12 R1e (SAF-34; spec R1 section 6): scr-saf-training-record (/admin/identity/qualifications/:id/print, qualifications.view). The
 * printable training record of a scoped qualification (GET /qualifications/{id}/certificate, audited): heading "Training record", the
 * employee, role, procedure and revision, trained on, trainer and evidence. Read-only; one column at phone width.
 */
@Component({
  selector: 'ww-safety-training-record',
  imports: [RouterLink, StateBanner, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`@media print{.tr-actions,.ww-crumbs{display:none}}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/identity/qualified-on">{{ s.crumb }}</a></li><li aria-current="page">{{ heading() }}</li></ol></nav>
    @if (error(); as e) {
      @if (e.kind === 'not-found') { <div class="ww-empty"><h1>{{ s.notFound }}</h1><p>{{ s.notFoundBody }}</p></div> }
      @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (record(); as r) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ heading() }}</h1><p class="ww-sub">{{ r.employeeName }}</p></div>
        <div class="tr-actions"><button type="button" class="ww-btn" (click)="printNow()">{{ s.printNow }}</button></div></div>
      <section class="ww-card" data-testid="training-record"><dl class="ww-kv">
        <dt>{{ s.employee }}</dt><dd>{{ r.employeeName }}</dd>
        <dt>{{ s.type }}</dt><dd>{{ r.typeName }}</dd>
        <dt>{{ s.role }}</dt><dd>{{ roleLabel(r.roleCode) }}</dd>
        <dt>{{ s.procedure }}</dt><dd>{{ procedureLine(r) }}</dd>
        <dt>{{ s.revision }}</dt><dd>{{ r.revisionNo ?? c.dash }}</dd>
        <dt>{{ s.issuedOn }}</dt><dd>{{ r.issuedOn ?? c.dash }}</dd>
        @if (r.endedOn) { <dt>{{ s.endedOn }}</dt><dd>{{ r.endedOn }}</dd> }
        <dt>{{ s.trainer }}</dt><dd>{{ r.trainerName ?? c.dash }}</dd>
        <dt>{{ s.evidence }}</dt><dd>{{ r.evidenceName ?? c.dash }}</dd>
      </dl></section>
      <p class="ww-hint"><time [attr.datetime]="r.printedAt" [title]="r.printedAt | exact">{{ printedLine(r) }}</time></p>
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class TrainingRecordPage implements OnInit {
  readonly s = saf.trainingRecord;
  readonly c = saf.common;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  readonly record = signal<TrainingRecord | null>(null);
  readonly error = signal<ApiError | null>(null);
  /** The server's heading ("Training record"); never a certification wording. */
  readonly heading = computed(() => this.record()?.heading || this.s.heading);
  roleLabel = (code: string | null) => (code ? (this.s.roles[code] ?? code) : this.c.dash);
  procedureLine = (r: TrainingRecord) => (r.procedureIdentifier ? `${r.procedureIdentifier}${r.procedureTitle ? ': ' + r.procedureTitle : ''}` : this.c.dash);
  printedLine = (r: TrainingRecord) => fmt(this.s.printedAt, { time: friendly(r.printedAt) });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.record.set(await this.api.get<TrainingRecord>(`/qualifications/${this.route.snapshot.paramMap.get('id') ?? ''}/certificate`));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }

  printNow(): void {
    window.print();
  }
}

const INSTANTIATE_FORM = 'role-template-instance';

/**
 * Run 12 R1e (SAF-24; spec R1 section 6): scr-saf-role-templates (/admin/access/role-templates, roles.view). The role templates of the
 * packs on for the organization: label, family, per site, grants and instances (person, site, reason, since); Instantiate (roles.administer)
 * asks the person, the site and the reason and gives the template's grants at that site (client operation id; entries kept on a refusal).
 */
@Component({
  selector: 'ww-safety-role-templates',
  imports: [RouterLink, StateBanner, EmptyState, WoDialog, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/roles">{{ s.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      @if (!canAdminister) { <span class="ww-hint">{{ s.needsAdminister }}</span> }</div>
    @if (done(); as m) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ m }}</p></div> }
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (templates(); as list) {
      @if (!list.length) { <ww-empty-state [title]="s.none" [body]="s.noneBody" /> }
      @for (t of list; track t.code) {
        <section class="ww-card" [attr.aria-label]="t.label" [attr.data-template]="t.code">
          <div class="ww-pagehead"><div><h2>{{ t.label }}</h2><p class="ww-sub">{{ s.family }}: {{ t.family ?? c.dash }} - {{ s.perSite }}: {{ t.perSite ? c.yes : c.no }}</p></div>
            @if (canAdminister) { <button type="button" class="ww-btn" [attr.aria-label]="instantiateName(t)" (click)="openInstance(t)">{{ s.instantiate }}</button> }</div>
          <p><strong>{{ s.grants }}:</strong> {{ grantsText(t) }}</p>
          <h3>{{ s.instances }}</h3>
          @if (t.instances.length) {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.instances }}</caption>
              <thead><tr><th scope="col">{{ s.user }}</th><th scope="col">{{ s.site }}</th><th scope="col">{{ s.reason }}</th><th scope="col">{{ s.since }}</th></tr></thead>
              <tbody>@for (i of t.instances; track i.roleId + i.userId) {
                <tr><td>{{ personName(i.userId) }}</td><td>{{ siteName(i.siteId) }}</td><td>{{ i.reason }}</td>
                  <td><time [attr.datetime]="i.createdAt" [title]="i.createdAt | exact">{{ i.createdAt | friendly }}</time></td></tr>
              }</tbody></table></div>
          } @else { <p class="ww-muted">{{ s.instancesNone }}</p> }
        </section>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }

    @if (instantiating(); as t) {
      <ww-wo-dialog [heading]="dialogTitle(t)" [intro]="s.dialogIntro" (dismissed)="close()">
        <form [attr.data-ww-form]="formKey" class="ww-form" (submit)="$event.preventDefault(); instantiate(t)" novalidate>
          @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.failed }}</h2><p>{{ f }}</p></div></div> }
          <div class="ww-field" [class.is-invalid]="err()['userId']"><label for="ri-user">{{ s.user }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="ri-user" name="userId" [attr.aria-invalid]="err()['userId'] ? 'true' : null" [attr.aria-describedby]="err()['userId'] ? 'ri-user-e' : null" (change)="userId.set($any($event.target).value)">
              <option value="" [selected]="!userId()">{{ c.choose }}</option>
              @for (p of people(); track p.id) { <option [value]="p.id" [selected]="userId() === p.id">{{ p.name }}</option> }
            </select>@if (err()['userId']) { <span class="ww-error" id="ri-user-e">{{ err()['userId'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="err()['siteId']"><label for="ri-site">{{ s.site }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="ri-site" name="siteId" [attr.aria-invalid]="err()['siteId'] ? 'true' : null" [attr.aria-describedby]="err()['siteId'] ? 'ri-site-e' : null" (change)="siteId.set($any($event.target).value)">
              <option value="" [selected]="!siteId()">{{ c.choose }}</option>
              @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="siteId() === x.id">{{ x.name }}</option> }
            </select>@if (err()['siteId']) { <span class="ww-error" id="ri-site-e">{{ err()['siteId'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="err()['reason']"><label for="ri-reason">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-textarea" id="ri-reason" name="reason" rows="3" maxlength="500" [value]="reason()" [attr.aria-invalid]="err()['reason'] ? 'true' : null" [attr.aria-describedby]="err()['reason'] ? 'ri-reason-e' : null" (input)="reason.set($any($event.target).value)"></textarea>
            @if (err()['reason']) { <span class="ww-error" id="ri-reason-e">{{ err()['reason'] }}</span> }</div>
          <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="close()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.instantiate }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class RoleTemplatesPage implements OnInit {
  readonly s = saf.templates;
  readonly c = saf.common;
  readonly formKey = INSTANTIATE_FORM;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  readonly canAdminister = this.session.can('roles.administer');
  readonly templates = signal<RoleTemplate[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly people = signal<Person[]>([]);
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly instantiating = signal<RoleTemplate | null>(null);
  readonly userId = signal('');
  readonly siteId = signal('');
  readonly reason = signal('');
  readonly err = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly done = signal<string | null>(null);
  readonly busy = signal(false);
  private op = operationId();
  grantsText = (t: RoleTemplate) => t.grants.map((g) => `${g.area}.${g.verb}`).join(', ');
  personName = (id: string) => this.people().find((p) => p.id === id)?.name ?? this.c.dash;
  siteName = (id: string | null) => (id ? (this.sites().find((x) => x.id === id)?.name ?? this.c.dash) : this.c.dash);
  instantiateName = (t: RoleTemplate) => fmt(this.s.instantiateName, { label: t.label });
  dialogTitle = (t: RoleTemplate) => fmt(this.s.dialogTitle, { label: t.label });

  ngOnInit(): void {
    void readPeople(this.api).then((p) => this.people.set(p));
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.templates.set(itemsOf<RoleTemplate>(await this.api.get<unknown>('/role-templates')));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }

  openInstance(t: RoleTemplate): void {
    this.userId.set('');
    this.siteId.set(this.session.siteId() || (this.sites().length === 1 ? this.sites()[0].id : ''));
    this.reason.set('');
    this.err.set({});
    this.failure.set(null);
    this.op = operationId();
    this.instantiating.set(t);
  }

  close(): void {
    this.dirty.clear(INSTANTIATE_FORM);
    this.instantiating.set(null);
  }

  async instantiate(t: RoleTemplate): Promise<void> {
    const e: Record<string, string> = {};
    const reason = this.reason().trim();
    if (!this.userId()) e['userId'] = this.s.userRequired;
    if (!this.siteId()) e['siteId'] = this.s.siteRequired;
    if (reason.length < 3 || reason.length > 500) e['reason'] = fmt(this.c.reasonLength, { min: 3, max: 500 });
    this.err.set(e);
    if (Object.keys(e).length || this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    this.done.set(null);
    try {
      await this.api.post(`/role-templates/${encodeURIComponent(t.code)}/instances`, { userId: this.userId(), siteId: this.siteId(), reason }, { 'X-Client-Operation-Id': this.op });
      this.op = operationId();
      this.dirty.clear(INSTANTIATE_FORM);
      this.instantiating.set(null);
      const m = fmt(this.s.created, { label: t.label, name: this.personName(this.userId()) });
      this.done.set(m);
      this.toast.show(m);
      await this.load();
    } catch (x) {
      if (!keepsOperation(x)) this.op = operationId();
      const fe = mapFieldErrors(x, { userId: 'userId', siteId: 'siteId', reason: 'reason' });
      if (Object.keys(fe).length) this.err.set(fe);
      this.failure.set(keepsOperation(x) ? this.c.notSaved : messageOf(x, this.s.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
