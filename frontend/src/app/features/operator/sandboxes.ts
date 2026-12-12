import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { DirtyTracker } from '../../shell/dirty';
import { StateBanner } from '../../shell/ui';
import type { TemplateRow } from './templates';
import type { TenantListItem } from './tenants';

/** Run 6 R4b (PLT-32): the sandbox forms of the operator console (one constant; Cancel clears). */
export const SANDBOX_FORMS = { create: 'sbx-create-form', reset: 'sbx-reset-form' } as const;

/** Strings of scr-sbx-operator (lazy: only this page imports them). */
const sx = {
  title: 'Sandboxes',
  intro: 'Create and reset sandbox organizations from a template. Counts and state only.',
  crumb: 'Operator console',
  create: 'Create sandbox',
  whatTitle: 'What a sandbox is',
  what: 'A sandbox is a separate organization filled with synthetic data. No real tenant data is ever copied in. Notifications are suppressed and never sent. Exports are marked SANDBOX. API keys made in a sandbox do not work in production, and the reverse. Only a platform operator creates a sandbox.',
  registry: 'The registry shows counts and state only, never tenant records.',
  caption: 'Sandboxes',
  name: 'Name', code: 'Short code', parent: 'Parent organization', created: 'Created', lastReset: 'Last reset', state: 'State', action: 'Action',
  never: 'Never',
  none: '-',
  states: { active: 'Active', provisioning: 'Provisioning', offboarded: 'Replaced', offboarding: 'Being replaced', suspended: 'Suspended' } as Record<string, string>,
  seed: { ready: 'Ready', seeding: 'Filling with synthetic data', resetting: 'Resetting', failed: 'Seed failed' } as Record<string, string>,
  wait: 'Wait for the reset',
  reset: 'Reset',
  count: '{n} sandboxes',
  empty: 'No sandboxes yet',
  emptyBody: 'Create a sandbox from a sandbox template for training or testing.',
  formTitle: 'Create sandbox',
  fName: 'Name',
  fNameHint: 'Shown in the permanent banner inside the sandbox.',
  fCode: 'Short code',
  fCodeHint: '3 to 40 lowercase letters, digits or hyphens. Used to sign in to the sandbox.',
  fTemplate: 'Provisioning template',
  chooseTemplate: 'Choose a template',
  fTemplateHint: 'Seed data is synthetic and comes from the template only.',
  fParent: 'Parent organization',
  noParent: 'None',
  fZone: 'Default time zone',
  fEmail: 'First administrator email',
  fEmailHint: 'This person is invited to the sandbox only. Notifications are suppressed in a sandbox, so share the sign-in link yourself.',
  cancel: 'Cancel',
  req: '(required)',
  opt: '(optional)',
  nameRequired: 'Enter a name.',
  codeInvalid: 'Use 3 to 40 lowercase letters, digits or hyphens, starting and ending with a letter or digit.',
  templateRequired: 'Choose a template.',
  zoneRequired: 'Enter a time zone such as America/Chicago.',
  emailInvalid: 'Enter an email address.',
  createdTitle: 'Sandbox {code} created',
  resetTitle: 'Sandbox replaced: the new sandbox is {code}',
  link: 'Sign-in link for the first administrator (shown once; it works only for this sandbox):',
  noLink: 'No invitation link was made.',
  done: 'I have shared it',
  resetHead: 'Reset {name}?',
  resetBody: 'Reset replaces the sandbox: a new sandbox with fresh synthetic data is made from the template and this one is offboarded. Its users and keys are not carried over. This cannot be undone.',
  reason: 'Reason',
  reasonRequired: 'Enter why the sandbox is reset.',
  confirmCode: "Type the sandbox's short code to confirm",
  confirmMismatch: 'The short code does not match. Type {code} to confirm.',
  keep: 'Keep sandbox',
  resetSubmit: 'Reset sandbox',
  failed: 'The change could not be saved. Try again.',
  whatData: 'Sandboxes',
  loading: 'Loading...',
  whatList: 'sandbox list',
};

interface SandboxItem {
  id: string; code: string; name: string; parentCode: string | null; status: string; seedState: string; createdAt: string; lastResetAt: string | null; replacedById: string | null;
}
interface SandboxResult {
  id: string; code: string; status: string; seedState: string; replacesId: string | null; firstAdminAcceptPath: string | null; firstAdminInvitationExpiresAt: string | null;
}

const CODE = /^[a-z0-9](?:[a-z0-9-]{1,38})[a-z0-9]$/;
const EMAIL = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;

function problemText(x: ApiError, fallback: string): string {
  const b = (x.body && typeof x.body === 'object' ? x.body : {}) as Record<string, unknown>;
  return x.problem?.detail || (typeof b['detail'] === 'string' ? (b['detail'] as string) : '') || fallback;
}

/**
 * scr-sbx-operator "Sandboxes" (/operator/sandboxes; PLT-32-AC1..AC5, A8, RS7): the operator realm only (counts and state, never tenant
 * records). GET /operator/sandboxes lists them; Create (POST /operator/sandboxes) uses a sandbox template (GET /operator/templates, only the
 * sandbox kind when the server says the kind) and shows the first administrator's sign-in link ONCE; Reset = replace (POST
 * /operator/sandboxes/{id}/reset { reason, confirmCode }) after the short code is typed. Every refusal is the server's message.
 */
@Component({
  selector: 'ww-op-sandboxes',
  imports: [StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.sbx-form{max-width:640px;min-width:0}.sbx-form .ww-input,.sbx-form .ww-select,.sbx-form .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}
    td{overflow-wrap:anywhere}code{overflow-wrap:anywhere}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ s.crumb }}&ngsp;</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      @if (!formOpen()) { <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" (click)="openForm()">{{ s.create }}</button></div> }</div>
    <div class="ww-banner ww-banner--locked" role="note"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
      <div><h2>{{ s.whatTitle }}</h2><p>{{ s.what }}</p></div></div>
    @if (made(); as m) {
      <section class="ww-card" role="status" aria-labelledby="sbx-made-h">
        <h2 id="sbx-made-h" tabindex="-1">{{ madeTitle(m) }}</h2>
        @if (m.r.firstAdminAcceptPath) { <p>{{ s.link }}</p><p><code>{{ origin + m.r.firstAdminAcceptPath }}</code></p> } @else { <p>{{ s.noLink }}</p> }
        <div class="ww-formfoot"><button type="button" class="ww-btn ww-btn--primary" (click)="made.set(null)">{{ s.done }}</button></div>
      </section>
    }
    @if (formOpen()) {
      <section class="ww-card" role="dialog" aria-modal="false" aria-labelledby="sbx-form-h">
        <h2 id="sbx-form-h">{{ s.formTitle }}</h2>
        <form class="ww-form sbx-form" [attr.data-ww-form]="forms.create" novalidate (submit)="$event.preventDefault(); create()">
          @if (failure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
          @let e = errs();
          <div class="ww-field" [class.is-invalid]="!!e['name']"><label for="sbx-name">{{ s.fName }} <span class="ww-req">{{ s.req }}</span></label>
            <input class="ww-input" id="sbx-name" name="name" maxlength="120" [value]="name()" (input)="name.set($any($event.target).value); drop('name')"
              [attr.aria-invalid]="e['name'] ? 'true' : null" [attr.aria-describedby]="e['name'] ? 'sbx-name-e sbx-name-h' : 'sbx-name-h'">
            <span class="ww-hint" id="sbx-name-h">{{ s.fNameHint }}</span>
            @if (e['name']) { <span class="ww-error" id="sbx-name-e">{{ e['name'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['code']"><label for="sbx-code">{{ s.fCode }} <span class="ww-req">{{ s.req }}</span></label>
            <input class="ww-input" id="sbx-code" name="code" maxlength="40" autocomplete="off" [value]="code()" (input)="code.set($any($event.target).value); drop('code')"
              [attr.aria-invalid]="e['code'] ? 'true' : null" [attr.aria-describedby]="e['code'] ? 'sbx-code-e sbx-code-h' : 'sbx-code-h'">
            <span class="ww-hint" id="sbx-code-h">{{ s.fCodeHint }}</span>
            @if (e['code']) { <span class="ww-error" id="sbx-code-e">{{ e['code'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['templateId']"><label for="sbx-tpl">{{ s.fTemplate }} <span class="ww-req">{{ s.req }}</span></label>
            <select class="ww-select" id="sbx-tpl" name="templateId" (change)="template.set($any($event.target).value); drop('templateId')"
              [attr.aria-invalid]="e['templateId'] ? 'true' : null" [attr.aria-describedby]="e['templateId'] ? 'sbx-tpl-e sbx-tpl-h' : 'sbx-tpl-h'">
              <option value="" [selected]="!template()">{{ s.chooseTemplate }}</option>
              @for (t of templates(); track t.id) { <option [value]="t.id" [selected]="template() === t.id">{{ t.name }}</option> }
            </select>
            <span class="ww-hint" id="sbx-tpl-h">{{ s.fTemplateHint }}</span>
            @if (e['templateId']) { <span class="ww-error" id="sbx-tpl-e">{{ e['templateId'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['parentOrgId']"><label for="sbx-parent">{{ s.fParent }} <span class="ww-req">{{ s.opt }}</span></label>
            <select class="ww-select" id="sbx-parent" name="parentOrgId" (change)="parent.set($any($event.target).value); drop('parentOrgId')"
              [attr.aria-describedby]="e['parentOrgId'] ? 'sbx-parent-e' : null">
              <option value="" [selected]="!parent()">{{ s.noParent }}</option>
              @for (t of tenants(); track t.id) { <option [value]="t.id" [selected]="parent() === t.id">{{ t.name }} ({{ t.code }})</option> }
            </select>
            @if (e['parentOrgId']) { <span class="ww-error" id="sbx-parent-e">{{ e['parentOrgId'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['defaultTimeZone']"><label for="sbx-tz">{{ s.fZone }} <span class="ww-req">{{ s.req }}</span></label>
            <input class="ww-input" id="sbx-tz" name="defaultTimeZone" maxlength="64" [value]="zone()" (input)="zone.set($any($event.target).value); drop('defaultTimeZone')"
              [attr.aria-invalid]="e['defaultTimeZone'] ? 'true' : null" [attr.aria-describedby]="e['defaultTimeZone'] ? 'sbx-tz-e' : null">
            @if (e['defaultTimeZone']) { <span class="ww-error" id="sbx-tz-e">{{ e['defaultTimeZone'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['firstAdminEmail']"><label for="sbx-email">{{ s.fEmail }} <span class="ww-req">{{ s.req }}</span></label>
            <input class="ww-input" id="sbx-email" type="email" name="firstAdminEmail" maxlength="254" [value]="email()" (input)="email.set($any($event.target).value); drop('firstAdminEmail')"
              [attr.aria-invalid]="e['firstAdminEmail'] ? 'true' : null" [attr.aria-describedby]="e['firstAdminEmail'] ? 'sbx-email-e sbx-email-h' : 'sbx-email-h'">
            <span class="ww-hint" id="sbx-email-h">{{ s.fEmailHint }}</span>
            @if (e['firstAdminEmail']) { <span class="ww-error" id="sbx-email-e">{{ e['firstAdminEmail'] }}</span> }</div>
          <div class="ww-formfoot">
            <button type="button" class="ww-btn" (click)="cancel()">{{ s.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.create }}</button>
          </div>
        </form>
      </section>
    }
    <p class="ww-asof">{{ s.registry }}</p>
    @if (error(); as er) { <ww-state [error]="er" [what]="s.whatList" [whatData]="s.whatData" (retry)="load()" /> }
    @else if (list(); as l) {
      @if (!l.length) { <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.name }}</th><th scope="col">{{ s.code }}</th><th scope="col">{{ s.parent }}</th><th scope="col">{{ s.created }}</th>
            <th scope="col">{{ s.lastReset }}</th><th scope="col">{{ s.state }}</th><th scope="col">{{ s.action }}</th></tr></thead>
          <tbody>
            @for (x of l; track x.id) {
              <tr>
                <td class="ww-rec">{{ x.name }}&ngsp;</td>
                <td>{{ x.code }}&ngsp;</td>
                <td>{{ x.parentCode ?? s.none }}&ngsp;</td>
                <td>{{ day(x.createdAt) }}&ngsp;</td>
                <td>{{ x.lastResetAt ? day(x.lastResetAt) : s.never }}&ngsp;</td>
                <td>{{ stateText(x) }}&ngsp;</td>
                <td>
                  @if (resettable(x)) { <button type="button" class="ww-btn ww-btn-sm" (click)="askReset(x)">{{ s.reset }}</button> }
                  @else if (x.seedState === 'resetting' || x.seedState === 'seeding') { <span class="ww-hint">{{ s.wait }}</span> }
                </td>
              </tr>
            }
          </tbody></table></div>
        <p class="ww-listfoot">{{ count(l.length) }}</p>
      }
    } @else { <div class="ww-loading" role="status">{{ s.loading }}</div> }
    @if (resetting(); as x) {
      <section class="ww-card" role="dialog" aria-modal="false" aria-labelledby="sbx-reset-h">
        <h2 id="sbx-reset-h" tabindex="-1">{{ resetHead(x) }}</h2>
        <p>{{ s.resetBody }}</p>
        <form class="ww-form sbx-form" [attr.data-ww-form]="forms.reset" novalidate (submit)="$event.preventDefault(); reset(x)">
          @if (resetFailure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
          @let re = resetErrs();
          <div class="ww-field" [class.is-invalid]="!!re['reason']"><label for="sbx-reason">{{ s.reason }} <span class="ww-req">{{ s.req }}</span></label>
            <textarea class="ww-textarea" id="sbx-reason" name="reason" rows="2" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
              [attr.aria-invalid]="re['reason'] ? 'true' : null" [attr.aria-describedby]="re['reason'] ? 'sbx-reason-e' : null"></textarea>
            @if (re['reason']) { <span class="ww-error" id="sbx-reason-e">{{ re['reason'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!re['confirmCode']"><label for="sbx-confirm">{{ s.confirmCode }} <span class="ww-req">{{ s.req }}</span></label>
            <input class="ww-input" id="sbx-confirm" name="confirmCode" autocomplete="off" [value]="confirm()" (input)="confirm.set($any($event.target).value)"
              [attr.aria-invalid]="re['confirmCode'] ? 'true' : null" [attr.aria-describedby]="re['confirmCode'] ? 'sbx-confirm-e' : null">
            @if (re['confirmCode']) { <span class="ww-error" id="sbx-confirm-e">{{ re['confirmCode'] }}</span> }</div>
          <div class="ww-formfoot">
            <button type="button" class="ww-btn" (click)="closeReset()">{{ s.keep }}</button>
            <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ s.resetSubmit }}</button>
          </div>
        </form>
      </section>
    }
  `,
})
export class SandboxesPage implements OnInit {
  readonly s = sx;
  readonly forms = SANDBOX_FORMS;
  readonly origin = typeof location !== 'undefined' ? location.origin : '';
  private readonly api = inject(Api);
  private readonly dirty = inject(DirtyTracker);

  readonly list = signal<SandboxItem[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly allTemplates = signal<(TemplateRow & { kind?: string })[]>([]);
  readonly templates = computed(() => {
    const t = this.allTemplates().filter((x) => x.active);
    // K329: the server says the kind; an older server without it lists every active template (a production one is refused, 422)
    return t.some((x) => typeof x.kind === 'string') ? t.filter((x) => x.kind === 'sandbox') : t;
  });
  readonly tenants = signal<TenantListItem[]>([]);
  readonly formOpen = signal(false);
  readonly name = signal('');
  readonly code = signal('');
  readonly template = signal('');
  readonly parent = signal('');
  readonly zone = signal('America/Chicago');
  readonly email = signal('');
  readonly errs = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly made = signal<{ r: SandboxResult; reset: boolean } | null>(null);
  readonly resetting = signal<SandboxItem | null>(null);
  readonly reason = signal('');
  readonly confirm = signal('');
  readonly resetErrs = signal<Record<string, string>>({});
  readonly resetFailure = signal<string | null>(null);

  day = (iso: string) => (iso ?? '').slice(0, 10);
  count = (n: number) => fmt(this.s.count, { n });
  resettable = (x: SandboxItem) => x.status === 'active' && x.seedState === 'ready' && !x.replacedById;
  stateText = (x: SandboxItem) => {
    const st = this.s.states[x.status] ?? x.status;
    return x.seedState && x.seedState !== 'ready' ? `${st}: ${this.s.seed[x.seedState] ?? x.seedState}` : st;
  };
  madeTitle = (m: { r: SandboxResult; reset: boolean }) => fmt(m.reset ? this.s.resetTitle : this.s.createdTitle, { code: m.r.code });
  resetHead = (x: SandboxItem) => fmt(this.s.resetHead, { name: x.name });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const l = await this.api.get<unknown>('/operator/sandboxes');
      this.list.set(Array.isArray(l) ? (l as SandboxItem[]) : ((l as { items?: SandboxItem[] })?.items ?? []));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.list.set(null);
      this.error.set(x);
    }
  }

  openForm(): void {
    this.name.set('');
    this.code.set('');
    this.template.set('');
    this.parent.set('');
    this.zone.set('America/Chicago');
    this.email.set('');
    this.errs.set({});
    this.failure.set(null);
    this.made.set(null);
    this.formOpen.set(true);
    this.api.get<(TemplateRow & { kind?: string })[]>('/operator/templates').then((t) => this.allTemplates.set(Array.isArray(t) ? t : []), () => this.allTemplates.set([]));
    this.api.get<TenantListItem[]>('/operator/tenants').then((t) => this.tenants.set(Array.isArray(t) ? t : []), () => this.tenants.set([]));
    setTimeout(() => document.getElementById('sbx-name')?.focus());
  }

  cancel(): void {
    this.dirty.clear(this.forms.create);
    this.formOpen.set(false);
  }

  drop(key: string): void {
    if (!(key in this.errs())) return;
    const next = { ...this.errs() };
    delete next[key];
    this.errs.set(next);
  }

  async create(): Promise<void> {
    if (this.busy()) return;
    const errs: Record<string, string> = {};
    const body = {
      name: this.name().trim(), code: this.code().trim(), templateId: this.template(), parentOrgId: this.parent() || null, defaultTimeZone: this.zone().trim(),
      firstAdminEmail: this.email().trim(),
    };
    if (!body.name) errs['name'] = this.s.nameRequired;
    if (!CODE.test(body.code)) errs['code'] = this.s.codeInvalid;
    if (!body.templateId) errs['templateId'] = this.s.templateRequired;
    if (!body.defaultTimeZone) errs['defaultTimeZone'] = this.s.zoneRequired;
    if (!EMAIL.test(body.firstAdminEmail)) errs['firstAdminEmail'] = this.s.emailInvalid;
    this.failure.set(null);
    if (Object.keys(errs).length) {
      this.errs.set(errs);
      return;
    }
    this.busy.set(true);
    try {
      const r = await this.api.post<SandboxResult>('/operator/sandboxes', body);
      this.dirty.clear(this.forms.create);
      this.formOpen.set(false);
      this.made.set({ r, reset: false });
      setTimeout(() => document.getElementById('sbx-made-h')?.focus());
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe: Record<string, string> = {};
      for (const [k, v] of Object.entries(x.fieldErrors())) fe[k.charAt(0).toLowerCase() + k.slice(1)] = v;
      const known = new Set(['name', 'code', 'templateId', 'parentOrgId', 'defaultTimeZone', 'firstAdminEmail']);
      this.errs.set(Object.fromEntries(Object.entries(fe).filter(([k]) => known.has(k))));
      if (!Object.keys(fe).length || Object.keys(fe).some((k) => !known.has(k))) this.failure.set(problemText(x, this.s.failed));
    } finally {
      this.busy.set(false);
    }
  }

  askReset(x: SandboxItem): void {
    this.reason.set('');
    this.confirm.set('');
    this.resetErrs.set({});
    this.resetFailure.set(null);
    this.made.set(null);
    this.resetting.set(x);
    setTimeout(() => document.getElementById('sbx-reset-h')?.focus());
  }

  closeReset(): void {
    this.dirty.clear(this.forms.reset);
    this.resetting.set(null);
  }

  async reset(x: SandboxItem): Promise<void> {
    if (this.busy()) return;
    const reason = this.reason().trim();
    const confirmCode = this.confirm().trim();
    const errs: Record<string, string> = {};
    if (!reason) errs['reason'] = this.s.reasonRequired;
    if (confirmCode !== x.code) errs['confirmCode'] = fmt(this.s.confirmMismatch, { code: x.code });
    this.resetFailure.set(null);
    this.resetErrs.set(errs);
    if (Object.keys(errs).length) return;
    this.busy.set(true);
    try {
      const r = await this.api.post<SandboxResult>(`/operator/sandboxes/${encodeURIComponent(x.id)}/reset`, { reason, confirmCode });
      this.dirty.clear(this.forms.reset);
      this.resetting.set(null);
      this.made.set({ r, reset: true });
      await this.load();
    } catch (e) {
      if (!(e instanceof ApiError)) throw e;
      const fe = e.fieldErrors();
      if (fe['reason'] || fe['confirmCode'] || fe['ConfirmCode']) this.resetErrs.set({ reason: fe['reason'] ?? '', confirmCode: fe['confirmCode'] ?? fe['ConfirmCode'] ?? '' });
      else this.resetFailure.set(problemText(e, this.s.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
