import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { ReportsAccess } from '../../core/reports-access';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { cfg } from '../../core/strings/config';
import { ntf } from '../../core/strings/notifications';
import { ConfirmData, ConfirmDialog, StateBanner } from '../../shell/ui';
import { SortHeader, SortState } from '../../shell/table/sort';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { StatusBadge } from '../../shell/table/status-badge';
import { Saved } from '../../shell/feedback';
import { when } from '../records/common';
import { PrintPreview, setTopBar } from './branding';
import { EMAIL, FormErrors, MailView, PlatformDefault, SettingsView, TemplateRow, routeError, templateChannels, text, wholeOrBlank } from './common';

export type SettingsTab = 'organization' | 'branding' | 'mail' | 'policy' | 'diagnostics';

export const SETTINGS_TABS: { key: SettingsTab; label: string }[] = [
  { key: 'organization', label: cfg.settings.tabOrganization },
  { key: 'branding', label: cfg.settings.tabBranding },
  { key: 'mail', label: cfg.settings.tabMail },
  { key: 'policy', label: cfg.settings.tabPolicy },
  { key: 'diagnostics', label: cfg.settings.tabDiagnostics },
];

/** The password and session policy form, as typed (text inputs, validated before the API sees them). */
export interface PolicyDraft {
  passwordMinLength: string;
  passwordHistoryDepth: string;
  passwordAgingDays: string;
  lockoutThreshold: string;
  lockoutMinutes: string;
  sessionIdleMinutes: string;
  sessionAbsoluteMinutes: string;
  /** UX1 (Standard 10.4): days an unfinished import draft is kept, 1-365, default 30. */
  importDraftDays: string;
}

export const POLICY_FIELDS: { key: keyof PolicyDraft; label: string; defaultKey: string; required?: boolean; hint?: string }[] = [
  { key: 'passwordMinLength', label: cfg.settings.minLength, defaultKey: 'password.min_length' },
  { key: 'passwordHistoryDepth', label: cfg.settings.historyDepth, defaultKey: 'password.history_depth' },
  { key: 'passwordAgingDays', label: cfg.settings.aging, defaultKey: 'password.max_age_days', hint: cfg.settings.agingHint },
  { key: 'lockoutThreshold', label: cfg.settings.lockoutThreshold, defaultKey: 'lockout.threshold' },
  { key: 'lockoutMinutes', label: cfg.settings.lockoutMinutes, defaultKey: 'lockout.base_minutes' },
  { key: 'sessionIdleMinutes', label: cfg.settings.idle, defaultKey: 'session.idle_minutes', required: true },
  { key: 'sessionAbsoluteMinutes', label: cfg.settings.absolute, defaultKey: 'session.absolute_hours' },
  { key: 'importDraftDays', label: cfg.settings.importDraftDays, defaultKey: 'import.draft_days', required: true, hint: cfg.settings.importDraftDaysHint },
];

/** Whole numbers greater than zero; the idle timeout is required; the absolute timeout is not shorter than the idle one. */
export function validatePolicy(d: PolicyDraft): Record<string, string> {
  const e: Record<string, string> = {};
  for (const f of POLICY_FIELDS) {
    const v = wholeOrBlank(d[f.key]);
    if (f.key === 'importDraftDays') {
      if (v === null || Number.isNaN(v) || v < 1 || v > 365) e[f.key] = cfg.settings.importDraftDaysRange;
      continue;
    }
    if (v === null && f.required) e[f.key] = cfg.settings.idleRequired;
    else if (Number.isNaN(v)) e[f.key] = f.key === 'sessionIdleMinutes' ? cfg.settings.idleRequired : cfg.common.wholeNumber;
  }
  const idle = wholeOrBlank(d.sessionIdleMinutes);
  const abs = wholeOrBlank(d.sessionAbsoluteMinutes);
  if (!e['sessionAbsoluteMinutes'] && idle && abs && abs < idle) e['sessionAbsoluteMinutes'] = cfg.settings.absoluteOrder;
  return e;
}

/** The rule-provenance line shown next to a policy value (ui-spec section 4). */
export function defaultLine(defaults: PlatformDefault[], key: string): string {
  const d = defaults.find((x) => x.key === key);
  if (!d) return cfg.settings.noPlatformDefault;
  const raw = d.number ?? (d.bool === null ? null : d.bool ? cfg.common.yes : cfg.common.no);
  const value = d.unit && d.number !== null ? fmt(cfg.settings.valueUnit, { value: d.number, unit: d.unit }) : text(raw);
  return fmt(cfg.settings.platformDefault, { value, citation: d.citation ?? cfg.common.dash, version: d.version ?? cfg.common.dash, from: d.effectiveFrom ?? cfg.common.dash });
}

export function paletteLabel(key: string): string {
  return cfg.settings.palette[key] ?? key;
}

/** Reads a file as base64 without the data-URL prefix. */
export function readBase64(file: Blob): Promise<string> {
  return new Promise((resolve, reject) => {
    const r = new FileReader();
    r.onload = () => resolve(String(r.result).replace(/^data:[^,]*,/, ''));
    r.onerror = () => reject(r.error);
    r.readAsDataURL(file);
  });
}

export function logoType(file: File): string | null {
  const name = file.name.toLowerCase();
  if (file.type === 'image/png' || name.endsWith('.png')) return 'image/png';
  if (file.type === 'image/svg+xml' || name.endsWith('.svg')) return 'image/svg+xml';
  return null;
}

/** scr-plt-orgsettings-detail (SCR-PLT-004): one settings record per organization, in five tabs. */
@Component({
  selector: 'ww-org-settings',
  imports: [FormsModule, NgTemplateOutlet, RouterLink, StateBanner, PrintPreview],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/sites">{{ c.nav.admin }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.title }}</h1><p class="ww-sub">{{ s.intro }} @if (!canEdit) { <span class="ww-chip ww-chip--neutral">{{ readOnlyChip }}</span> }</p></div>
      @if (kpiPointer()) { <div class="ww-actions"><a class="ww-btn" routerLink="/reports/kpi/settings">{{ kpiSettings }}</a></div> }
    </div>
    @if (!canEdit) {
      <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><h2>{{ c.common.readOnlyTitle }}</h2><p>{{ s.lockedBody }}</p></div></div>
    }
    @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
    @if (form.summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ form.summary() }}</h2><p>{{ c.common.fixBelow }}</p></div></div> }
    <ww-state [error]="actionError()" [what]="s.what" [whatData]="s.whatData" (retry)="reload()" />
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') {
        <div class="ww-empty"><h2>{{ notFound }}</h2><p>{{ c.common.notFoundBody }}</p></div>
      } @else {
        <ww-state [error]="e" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="s.unavailableBody" (retry)="load()" />
      }
    } @else if (view(); as v) {
      <nav class="ww-tabs" [attr.aria-label]="s.tabs">
        @for (t of tabs; track t.key) {
          <a routerLink="/admin/settings" [queryParams]="t.key === 'organization' ? {} : { tab: t.key }" [attr.aria-current]="tab() === t.key ? 'page' : null">{{ t.label }}</a>
        }
      </nav>
      @switch (tab()) {
        @case ('organization') {
          <form class="ww-form ww-form--wide" (ngSubmit)="saveOrganization()" novalidate data-ww-form="settings-organization">
            <div class="ww-grid2">
              <div class="ww-field"><label for="on">{{ s.orgName }}</label><input class="ww-input" id="on" type="text" [value]="v.organization.name" readonly aria-describedby="on-h" /><span class="ww-hint" id="on-h">{{ s.operatorManaged }}</span></div>
              <div class="ww-field"><label for="oc">{{ s.orgCode }}</label><input class="ww-input" id="oc" type="text" [value]="v.organization.code" readonly aria-describedby="on-h" /></div>
              <div class="ww-field"><label for="oz">{{ s.orgZone }}</label><input class="ww-input" id="oz" type="text" [value]="v.organization.defaultTimeZone" readonly aria-describedby="on-h" /></div>
              <div class="ww-field" [class.is-invalid]="e()['licenseeDisplayName']"><label for="lic">{{ s.licensee }} <span class="ww-req">{{ req }}</span></label>
                <input class="ww-input" id="lic" name="lic" type="text" maxlength="200" [(ngModel)]="licensee" [disabled]="!canEdit" [attr.aria-invalid]="!!e()['licenseeDisplayName']" aria-describedby="lic-h lic-e" />
                <span class="ww-hint" id="lic-h">{{ s.licenseeHint }}</span>
                @if (e()['licenseeDisplayName']) { <span class="ww-error" id="lic-e">{{ e()['licenseeDisplayName'] }}</span> }</div>
            </div>
            <div class="ww-field" [class.is-invalid]="e()['creatorCannotApprove']">
              <div class="ww-check"><input type="checkbox" id="cca" name="cca" [(ngModel)]="creatorRule" [disabled]="!canAdmin" aria-describedby="cca-h cca-e" /><label for="cca">{{ s.creatorRule }}</label></div>
              <span class="ww-hint" id="cca-h">{{ s.creatorRuleHint }}</span>
              @if (e()['creatorCannotApprove']) { <span class="ww-error" id="cca-e">{{ e()['creatorCannotApprove'] }}</span> }
            </div>
            <ng-container *ngTemplateOutlet="noteField" />
            <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="!canEdit || busy()">{{ c.common.saveSettings }}</button></div>
          </form>
          <h2>{{ s.linksTitle }}</h2>
          <p><a class="ww-btn ww-btn-sm" routerLink="/admin/sso">{{ s.openSso }}</a> <a class="ww-btn ww-btn-sm" routerLink="/records/retention">{{ s.openRetention }}</a></p>
          <h2>{{ s.configTitle }}</h2>
          <ul>
            <li><a routerLink="/admin/packs">{{ s.packSwitches }}</a></li>
            <li><a routerLink="/admin/packs/content">{{ s.packContent }}</a></li>
            <!-- Run 15 R1 (REC-01): the Regulated records pack settings (its route guard's verb; inline literal for the bundle budget) -->
            @if (canConfigView) { <li><a routerLink="/regulated-records/settings">Regulated records settings</a></li> }
            <li><a routerLink="/admin/lists">{{ s.lists }}</a></li>
            <li><a routerLink="/admin/custom-fields">{{ s.customFields }}</a></li>
            <li><a routerLink="/admin/numbering">{{ s.numbering }}</a></li>
            <li><a routerLink="/admin/settings/templates">{{ s.templates }}</a></li>
            <li><a routerLink="/admin/config-changes">{{ s.changeLog }}</a></li>
          </ul>
        }
        @case ('branding') {
          <form class="ww-form ww-form--wide" (ngSubmit)="saveBranding()" novalidate data-ww-form="settings-branding">
            <div class="ww-grid2">
              <div class="ww-field"><label for="ln">{{ s.printedName }}</label><input class="ww-input" id="ln" type="text" [value]="v.licenseeDisplayName ?? ''" readonly aria-describedby="ln-h" /><span class="ww-hint" id="ln-h">{{ s.printedNameHint }}</span></div>
              <div class="ww-field" [class.is-invalid]="e()['topBar']"><label for="tb">{{ s.topBar }}</label>
                <select class="ww-select" id="tb" name="tb" [(ngModel)]="topBar" [disabled]="!canEdit" aria-describedby="tb-h tb-e">
                  @for (k of v.topBarPalette; track k) { <option [value]="k">{{ palette(k) }}</option> }
                </select><span class="ww-hint" id="tb-h">{{ s.topBarHint }}</span>
                @if (e()['topBar']) { <span class="ww-error" id="tb-e">{{ e()['topBar'] }}</span> }</div>
            </div>
            <ng-container *ngTemplateOutlet="noteField" />
            <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="!canEdit || busy()">{{ c.common.saveSettings }}</button></div>
          </form>
          <form class="ww-form ww-form--wide" (ngSubmit)="uploadLogo()" novalidate data-ww-form="settings-logo">
            <div class="ww-field" [class.is-invalid]="e()['logo']"><label for="lg">{{ s.logo }} <span class="ww-req">{{ opt }}</span></label>
              <input class="ww-input" id="lg" name="lg" type="file" accept=".png,.svg,image/png,image/svg+xml" [disabled]="!canEdit" (change)="pick($event)" aria-describedby="lg-h lg-e" />
              <span class="ww-hint" id="lg-h">{{ s.logoHint }} {{ v.branding.hasLogo ? currentLogo(v) : s.noLogo }}</span>
              @if (e()['logo']) { <span class="ww-error" id="lg-e">{{ e()['logo'] }}</span> }</div>
            <div class="ww-formfoot"><button class="ww-btn" type="submit" [disabled]="!canEdit || busy()">{{ s.uploadLogo }}</button></div>
          </form>
          <ww-print-preview [name]="v.licenseeDisplayName ?? v.organization.name" [hasLogo]="v.branding.hasLogo" [rowVersion]="v.rowVersion" />
        }
        @case ('mail') {
          @if (mailState() === 'loading') {
            <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ mailLoading }}</div>
          } @else if (mailState() === 'missing') {
            <div class="ww-banner ww-banner--info" role="status" data-testid="mail-missing"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><h2>{{ mailMissing }}</h2><p>{{ c.common.notAvailableBody }}</p></div></div>
          } @else if (mailState() === 'error') {
            <ww-state [error]="mailError()" [what]="s.mailWhat" [whatData]="s.mailWhat" (retry)="loadMail()" />
          } @else {
            @if (testResult(); as t) {
              <!-- Run 7 CO-R7-10: suppressed (a sandbox sends no email) is information, shown with the server's own reason -->
              <div class="ww-banner" [class.ww-banner--success]="t.outcome === 'sent'" [class.ww-banner--info]="t.outcome === 'suppressed'"
                [class.ww-banner--error]="t.outcome !== 'sent' && t.outcome !== 'suppressed'" role="status">
                <span class="ww-banner-ico" aria-hidden="true">{{ t.outcome === 'sent' ? '&#10003;' : t.outcome === 'suppressed' ? '&#9432;' : '&#10006;' }}</span>
                <p>{{ t.outcome === 'sent' ? s.testSent : t.outcome === 'suppressed' ? (t.reason ?? '') : testFailed(t.reason) }}</p></div>
            }
            <form class="ww-form ww-form--wide" (ngSubmit)="saveMail()" novalidate data-ww-form="settings-mail">
              <div class="ww-grid2">
                <div class="ww-field" [class.is-invalid]="e()['host']"><label for="mh">{{ s.mailHost }} <span class="ww-req">{{ opt }}</span></label>
                  <input class="ww-input" id="mh" name="mh" type="text" [(ngModel)]="mail.host" [disabled]="!canEdit" aria-describedby="mh-e" />
                  @if (e()['host']) { <span class="ww-error" id="mh-e">{{ e()['host'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="e()['port']"><label for="mp">{{ s.mailPort }} <span class="ww-req">{{ opt }}</span></label>
                  <input class="ww-input" id="mp" name="mp" type="text" inputmode="numeric" [(ngModel)]="mail.port" [disabled]="!canEdit" aria-describedby="mp-e" />
                  @if (e()['port']) { <span class="ww-error" id="mp-e">{{ e()['port'] }}</span> }</div>
                <div class="ww-field"><label for="mc">{{ s.mailSecurity }}</label>
                  <select class="ww-select" id="mc" name="mc" [(ngModel)]="mail.security" [disabled]="!canEdit">
                    <option value="none">{{ s.secNone }}</option><option value="starttls">{{ s.secStarttls }}</option><option value="tls">{{ s.secTls }}</option></select></div>
                <div class="ww-field"><label for="mn">{{ s.senderName }} <span class="ww-req">{{ opt }}</span></label><input class="ww-input" id="mn" name="mn" type="text" [(ngModel)]="mail.senderName" [disabled]="!canEdit" /></div>
                <div class="ww-field" [class.is-invalid]="e()['senderAddress']"><label for="ms">{{ s.senderAddress }} <span class="ww-req">{{ opt }}</span></label>
                  <input class="ww-input" id="ms" name="ms" type="email" [(ngModel)]="mail.senderAddress" [disabled]="!canEdit" aria-describedby="ms-e" />
                  @if (e()['senderAddress']) { <span class="ww-error" id="ms-e">{{ e()['senderAddress'] }}</span> }</div>
                <div class="ww-field"><label for="mu">{{ s.mailUser }} <span class="ww-req">{{ opt }}</span></label><input class="ww-input" id="mu" name="mu" type="text" autocomplete="off" [(ngModel)]="mail.accountName" [disabled]="!canEdit" /></div>
                <div class="ww-field" [class.is-invalid]="e()['secret']"><label for="mk">{{ s.mailSecret }} <span class="ww-req">{{ opt }}</span></label>
                  <input class="ww-input" id="mk" name="mk" type="password" autocomplete="new-password" [(ngModel)]="mail.secret" [disabled]="!canEdit" aria-describedby="mk-h mk-e" />
                  <span class="ww-hint" id="mk-h">{{ s.mailSecretHint }} <b data-testid="mail-secret-state">{{ mailView()?.secretSet ? s.secretSet : s.secretNotSet }}</b></span>
                  @if (e()['secret']) { <span class="ww-error" id="mk-e">{{ e()['secret'] }}</span> }</div>
              </div>
              <ng-container *ngTemplateOutlet="noteField" />
              <p class="ww-hint">{{ s.testHint }}</p>
              @if (testTo(); as to) { <p class="ww-hint" data-testid="mail-test-to">{{ testToText(to) }}</p> }
              <div class="ww-formfoot">
                <button class="ww-btn ww-btn--primary" type="submit" [disabled]="!canEdit || busy()">{{ c.common.saveSettings }}</button>
                <button class="ww-btn" type="button" [disabled]="!canEdit || busy() || !testTo()" (click)="sendTest()">{{ s.sendTest }}</button>
              </div>
            </form>
          }
        }
        @case ('policy') {
          <form class="ww-form ww-form--wide" (ngSubmit)="savePolicy()" novalidate data-ww-form="settings-policy">
            <div class="ww-grid2">
              @for (f of policyFields; track f.key) {
                <div class="ww-field" [class.is-invalid]="e()[f.key]"><label [for]="'p-' + f.key">{{ f.label }} <span class="ww-req">{{ f.required ? req : opt }}</span></label>
                  <input class="ww-input" [id]="'p-' + f.key" [name]="'p-' + f.key" type="text" inputmode="numeric" [(ngModel)]="policy[f.key]" [disabled]="!canEdit"
                    [attr.aria-invalid]="!!e()[f.key]" [attr.aria-describedby]="'p-' + f.key + '-d p-' + f.key + '-e'" />
                  <span class="ww-hint" [id]="'p-' + f.key + '-d'">@if (f.hint) { {{ f.hint }} }{{ defaultOf(v, f.defaultKey) }}</span>
                  @if (e()[f.key]) { <span class="ww-error" [id]="'p-' + f.key + '-e'">{{ e()[f.key] }}</span> }</div>
              }
            </div>
            <p class="ww-hint">{{ s.policyHint }}</p>
            <ng-container *ngTemplateOutlet="noteField" />
            <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="!canEdit || busy()">{{ c.common.saveSettings }}</button></div>
          </form>
        }
        @case ('diagnostics') {
          <form class="ww-form ww-form--wide" (ngSubmit)="saveDiagnostics()" novalidate data-ww-form="settings-diagnostics">
            <div class="ww-check"><input type="checkbox" id="dg" name="dg" [(ngModel)]="diagnostics" [disabled]="!canEdit" aria-describedby="dg-h" /><label for="dg">{{ s.diagnostics }}</label></div>
            <p class="ww-hint" id="dg-h">{{ s.diagnosticsHint }}</p>
            <ng-container *ngTemplateOutlet="noteField" />
            <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="!canEdit || busy()">{{ c.common.saveSettings }}</button></div>
          </form>
        }
      }
      @if (v.updatedAt) { <p class="ww-asof">{{ updatedLine(v) }}</p> }
      <p class="ww-asof">{{ c.common.provenance }}</p>
    } @else {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ loadingText }}</div>
    }
    <ng-template #noteField>
      <div class="ww-field"><label for="note">{{ c.common.note }} <span class="ww-req">{{ opt }}</span></label>
        <textarea class="ww-textarea" id="note" name="note" maxlength="1000" [(ngModel)]="note" [ngModelOptions]="{ standalone: true }" [disabled]="!canEdit" aria-describedby="note-h"></textarea>
        <span class="ww-hint" id="note-h">{{ c.common.noteHint }}</span></div>
    </ng-template>
  `,
})
export class SettingsPage implements OnInit {
  readonly c = cfg;
  readonly s = cfg.settings;
  readonly tabs = SETTINGS_TABS;
  readonly policyFields = POLICY_FIELDS;
  readonly req = en.common.required;
  readonly opt = en.common.optional;
  readonly readOnlyChip = en.common.readOnly;
  readonly notFound = en.common.notFound;
  readonly mailLoading = fmt(cfg.common.loadingWhat, { what: cfg.settings.mailWhat.toLowerCase() });
  readonly loadingText = fmt(cfg.common.loadingWhat, { what: cfg.settings.what });
  readonly mailMissing = fmt(cfg.common.notAvailableTitle, { what: cfg.settings.mailWhat });
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly dialog = inject(MatDialog);
  private readonly saved = inject(Saved);
  readonly session = inject(Session);
  private readonly reportsAccess = inject(ReportsAccess);
  /** Run 6 R2b C-16: a pointer to the KPI settings, only on the server's catalog decision (no request without reports.view). Lazy literal. */
  readonly kpiSettings = 'KPI settings';
  readonly kpiPointer = signal(false);
  readonly canEdit = this.session.can('organization.edit');
  readonly canAdmin = this.session.can('organization.administer');
  /** Run 15 R1 (REC-01): the Regulated records settings link (the route's verb). */
  readonly canConfigView = this.session.can('configuration.view');

  readonly tab = signal<SettingsTab>('organization');
  readonly view = signal<SettingsView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);
  readonly busy = signal(false);
  readonly form = new FormErrors();
  readonly e = this.form.err;

  readonly mailState = signal<'loading' | 'ready' | 'missing' | 'error'>('loading');
  readonly mailView = signal<MailView | null>(null);
  readonly mailError = signal<ApiError | null>(null);
  readonly testResult = signal<{ outcome: 'sent' | 'failed' | 'suppressed'; reason: string | null } | null>(null);
  /** Run 7 CO-R7-10: the test email goes to the signed-in person's own address (no free-typed recipient; the server requires `to`). */
  readonly testTo = () => this.session.me()?.user?.email ?? null;

  licensee = '';
  creatorRule = true;
  topBar = 'brand';
  diagnostics = false;
  note = '';
  logoFile: File | null = null;
  policy: PolicyDraft = { passwordMinLength: '', passwordHistoryDepth: '', passwordAgingDays: '', lockoutThreshold: '', lockoutMinutes: '', sessionIdleMinutes: '', sessionAbsoluteMinutes: '', importDraftDays: '30' };
  mail = { host: '', port: '', security: 'starttls' as MailView['security'], senderName: '', senderAddress: '', accountName: '', secret: '' };

  palette = paletteLabel;
  defaultOf = (v: SettingsView, key: string) => defaultLine(v.platformDefaults ?? [], key);
  currentLogo = (v: SettingsView) => fmt(cfg.settings.currentLogo, { name: v.branding.logoName ?? '' });
  testFailed = (reason: string | null) => fmt(cfg.settings.testFailed, { reason: reason ?? '' });
  testToText = (email: string) => fmt(cfg.settings.testTo, { email });
  updatedLine = (v: SettingsView) => fmt(cfg.settings.updated, { time: when(v.updatedAt), name: v.updatedByName ?? '' });

  ngOnInit(): void {
    this.reportsAccess.load().then((v) => this.kpiPointer.set(v?.catalog === true));
    this.route.queryParamMap.subscribe((q) => {
      const t = q.get('tab') as SettingsTab | null;
      this.tab.set(t && SETTINGS_TABS.some((x) => x.key === t) ? t : 'organization');
      this.form.clear();
      this.notice.set(null);
    });
    void this.load();
    void this.loadMail();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.actionError.set(null);
    try {
      this.fill(await this.api.get<SettingsView>('/settings'));
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  reload(): void {
    void this.load();
    void this.loadMail();
  }

  async loadMail(): Promise<void> {
    this.mailState.set('loading');
    try {
      const m = await this.api.get<MailView>('/settings/mail');
      this.mailView.set(m);
      this.mail = { host: m.host ?? '', port: text(m.port), security: m.security ?? 'starttls', senderName: m.senderName ?? '', senderAddress: m.senderAddress ?? '', accountName: m.accountName ?? '', secret: '' };
      this.mailState.set('ready');
    } catch (x) {
      // the mail API is built in parallel by the notifications builder: absent means "not in this build yet", never an error page
      if (x instanceof ApiError && x.status === 404) this.mailState.set('missing');
      else {
        this.mailError.set(x as ApiError);
        this.mailState.set('error');
      }
    }
  }

  private fill(v: SettingsView): void {
    this.view.set(v);
    this.licensee = v.licenseeDisplayName ?? '';
    this.creatorRule = v.creatorCannotApprove;
    this.topBar = v.branding.topBar ?? 'brand';
    this.diagnostics = v.diagnosticsOptIn;
    const p = v.policy;
    this.policy = {
      passwordMinLength: text(p.passwordMinLength), passwordHistoryDepth: text(p.passwordHistoryDepth), passwordAgingDays: text(p.passwordAgingDays),
      lockoutThreshold: text(p.lockoutThreshold), lockoutMinutes: text(p.lockoutMinutes), sessionIdleMinutes: text(p.sessionIdleMinutes),
      sessionAbsoluteMinutes: text(p.sessionAbsoluteMinutes), importDraftDays: text(p.importDraftDays ?? 30),
    };
  }

  private async save(call: () => Promise<SettingsView | void>): Promise<void> {
    this.busy.set(true);
    this.actionError.set(null);
    this.notice.set(null);
    try {
      const v = await call();
      if (v) this.fill(v);
      this.note = '';
      this.form.clear();
      // UX1 rule 9.10: every settings section save is confirmed by the Saved toast, naming the section
      this.saved.saved(fmt(cfg.ux.sectionSaved, { section: SETTINGS_TABS.find((t) => t.key === this.tab())?.label ?? cfg.settings.title }));
    } catch (x) {
      routeError(x, this.form, this.actionError);
    } finally {
      this.busy.set(false);
    }
  }

  async saveOrganization(): Promise<void> {
    const v = this.view()!;
    const lic = this.licensee.trim();
    const errs: Record<string, string> = {};
    if (!lic) errs['licenseeDisplayName'] = cfg.settings.licenseeRequired;
    else if (lic.length > 200) errs['licenseeDisplayName'] = fmt(cfg.common.tooLong, { max: 200 });
    if (this.form.set(errs)) return;
    const licChanged = lic !== (v.licenseeDisplayName ?? '');
    const ruleChanged = this.canAdmin && this.creatorRule !== v.creatorCannotApprove;
    if (!licChanged && !ruleChanged) {
      this.notice.set(cfg.settings.noChange);
      return;
    }
    let ruleNote = this.note.trim();
    if (ruleChanged && !this.creatorRule) {
      const data: ConfirmData = { title: cfg.settings.creatorOffTitle, body: cfg.settings.creatorOffBody, confirmLabel: cfg.settings.creatorOffConfirm, danger: true, reasonLabel: cfg.settings.creatorOffNote };
      const r = await firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '520px' }).afterClosed());
      if (typeof r !== 'string' || !r.trim()) return;
      ruleNote = r;
    }
    await this.save(async () => {
      let out: SettingsView | undefined;
      if (licChanged) out = await this.api.put<SettingsView>('/settings/organization', { licenseeDisplayName: lic, rowVersion: v.rowVersion, note: this.note.trim() || null });
      if (ruleChanged) out = await this.api.put<SettingsView>('/settings/approvals', { creatorCannotApprove: this.creatorRule, note: ruleNote || null });
      return out;
    });
  }

  async saveBranding(): Promise<void> {
    const v = this.view()!;
    await this.save(() => this.api.put<SettingsView>('/settings/branding', { topBar: this.topBar, rowVersion: v.rowVersion, note: this.note.trim() || null }));
    setTopBar(this.view()?.branding.topBar ?? this.topBar);
  }

  pick(ev: Event): void {
    this.logoFile = (ev.target as HTMLInputElement).files?.[0] ?? null;
  }

  async uploadLogo(): Promise<void> {
    const f = this.logoFile;
    if (this.form.set(!f ? { logo: cfg.settings.logoRequired } : !logoType(f) ? { logo: cfg.settings.logoType } : {})) return;
    const v = this.view()!;
    await this.save(async () => this.api.post<SettingsView>('/settings/branding/logo', {
      fileName: f!.name, contentType: logoType(f!), dataBase64: await readBase64(f!), rowVersion: v.rowVersion, note: this.note.trim() || null,
    }));
  }

  async savePolicy(): Promise<void> {
    if (this.form.set(validatePolicy(this.policy))) return;
    const v = this.view()!;
    const n = (k: keyof PolicyDraft) => wholeOrBlank(this.policy[k]);
    await this.save(() => this.api.put<SettingsView>('/settings/policy', {
      passwordMinLength: n('passwordMinLength'), passwordHistoryDepth: n('passwordHistoryDepth'), passwordAgingDays: n('passwordAgingDays'),
      lockoutThreshold: n('lockoutThreshold'), lockoutMinutes: n('lockoutMinutes'), sessionIdleMinutes: n('sessionIdleMinutes'),
      sessionAbsoluteMinutes: n('sessionAbsoluteMinutes'), importDraftDays: n('importDraftDays'), rowVersion: v.rowVersion, note: this.note.trim() || null,
    }));
  }

  async saveDiagnostics(): Promise<void> {
    const v = this.view()!;
    await this.save(() => this.api.put<SettingsView>('/settings/diagnostics', { diagnosticsOptIn: this.diagnostics, rowVersion: v.rowVersion, note: this.note.trim() || null }));
  }

  async saveMail(): Promise<void> {
    const m = this.mail;
    const errs: Record<string, string> = {};
    const port = m.port.trim();
    if (port && (!/^\d+$/.test(port) || Number(port) < 1 || Number(port) > 65535)) errs['port'] = cfg.settings.portInvalid;
    if (m.senderAddress.trim() && !EMAIL.test(m.senderAddress.trim())) errs['senderAddress'] = cfg.settings.addressInvalid;
    if (this.form.set(errs)) return;
    await this.save(async () => {
      await this.api.put('/settings/mail', {
        host: m.host.trim() || null, port: port ? Number(port) : null, security: m.security, senderName: m.senderName.trim() || null,
        senderAddress: m.senderAddress.trim() || null, accountName: m.accountName.trim() || null, secret: m.secret ? m.secret : null,
        rowVersion: this.mailView()?.rowVersion ?? null, note: this.note.trim() || null,
      });
      await this.loadMail();
    });
  }

  async sendTest(): Promise<void> {
    this.testResult.set(null);
    this.busy.set(true);
    this.actionError.set(null);
    try {
      this.testResult.set(await this.api.post<{ outcome: 'sent' | 'failed' | 'suppressed'; reason: string | null }>('/settings/mail/test', { to: this.testTo() }));
    } catch (x) {
      routeError(x, this.form, this.actionError);
    } finally {
      this.busy.set(false);
    }
  }
}

/** ref-ntf-templates: notification templates, read only (built by the notifications release; absent until merged). */
@Component({
  selector: 'ww-templates',
  imports: [RouterLink, StateBanner, SortHeader, ListFoot, EmptyState, StatusBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/settings">{{ c.settings.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (missing()) {
      <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><h2>{{ missingTitle }}</h2><p>{{ c.common.notAvailableBody }}</p></div></div>
    } @else if (error()) {
      <ww-state [error]="error()" [what]="s.what" [whatData]="s.whatData" (retry)="load()" />
    } @else if (rows(); as list) {
      @if (list.length === 0) {
        <ww-empty-state [title]="s.empty" [body]="s.emptyBody" />
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th wwSort="type" [state]="sort" [label]="s.type"></th><th wwSort="channels" [state]="sort" [label]="s.channels"></th><th wwSort="emergency" [state]="sort" [label]="s.emergency"></th><th wwSort="subject" [state]="sort" [label]="s.subject"></th><th wwSort="source" [state]="sort" [label]="s.source"></th></tr></thead>
          <tbody>@for (t of sorted(); track t.typeCode) {
            <tr><td>{{ t.typeName }}</td><td>{{ channels(t) }}</td>
              <td><ww-status-badge [label]="t.emergency ? c.common.yes : c.common.no" [tone]="t.emergency ? 'warning' : 'neutral'" /></td>
              <td>{{ t.subject || c.common.dash }}</td>
              <td><ww-status-badge [label]="t.overridden ? s.override : s.standard" [tone]="t.overridden ? 'info' : 'neutral'" /></td></tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="list.length" [total]="list.length" [noun]="u.nouns['templates']" [showZone]="false" />
      }
    } @else {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ loading }}</div>
    }
  `,
})
export class TemplatesPage implements OnInit {
  readonly c = cfg;
  readonly s = cfg.templates;
  readonly missingTitle = fmt(cfg.common.notAvailableTitle, { what: cfg.templates.what });
  readonly loading = fmt(cfg.common.loadingWhat, { what: cfg.templates.what.toLowerCase() });
  private readonly api = inject(Api);
  readonly rows = signal<TemplateRow[] | null>(null);
  readonly missing = signal(false);
  readonly u = cfg.ux;
  channels = (t: TemplateRow) => templateChannels(t, ntf.delivery.channels, cfg.common.dash);
  readonly sort = new SortState('type');
  readonly sorted = computed(() => this.sort.apply(this.rows() ?? [], {
    type: (t) => t.typeName, channels: (t) => this.channels(t), emergency: (t) => t.emergency, subject: (t) => t.subject, source: (t) => t.overridden,
  }));
  readonly error = signal<ApiError | null>(null);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.rows.set(await this.api.get<TemplateRow[]>('/notifications/templates'));
    } catch (x) {
      if (x instanceof ApiError && x.status === 404) this.missing.set(true);
      else this.error.set(x as ApiError);
    }
  }
}
