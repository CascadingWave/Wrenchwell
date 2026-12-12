import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { cfg } from '../../core/strings/config';
import { StateBanner } from '../../shell/ui';
import { SortHeader, SortState } from '../../shell/table/sort';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { StatusBadge } from '../../shell/table/status-badge';
import { MainAction } from '../../shell/table/main-action';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { Saved } from '../../shell/feedback';
import { DirtyTracker } from '../../shell/dirty';
import { when } from '../records/common';
import { FormErrors, IdentityProviderView, SamlCertificate, SamlMetadataPreview, SamlSpInfo, isHttpsUrl, routeError } from './common';

export type ProviderProtocol = 'oidc' | 'saml2';

export interface ProviderDraft {
  /** C-01: absent means OpenID Connect (drafts made before SAML). */
  protocol?: ProviderProtocol;
  samlMetadataXml?: string;
  samlNameIdFormat?: string;
  samlClockSkewSeconds?: number;
  name: string;
  issuer: string;
  authorizationEndpoint: string;
  tokenEndpoint: string;
  jwksUri: string;
  clientId: string;
  clientSecret: string;
  scopes: string;
  emailClaim: string;
  linkByVerifiedEmail: boolean;
  allowLocalSignin: boolean;
}

export const SAML_PERSISTENT = 'urn:oasis:names:tc:SAML:2.0:nameid-format:persistent';

/** C-01: the NameID formats the service accepts (the persistent one is the default and the recommended one). */
export const SAML_NAME_ID_FORMATS: { value: string; label: string }[] = [
  { value: SAML_PERSISTENT, label: cfg.sso.nameIdPersistent },
  { value: 'urn:oasis:names:tc:SAML:1.1:nameid-format:emailAddress', label: cfg.sso.nameIdEmail },
  { value: 'urn:oasis:names:tc:SAML:1.1:nameid-format:unspecified', label: cfg.sso.nameIdUnspecified },
];

export const EMPTY_PROVIDER: ProviderDraft = {
  protocol: 'oidc', samlMetadataXml: '', samlNameIdFormat: SAML_PERSISTENT, samlClockSkewSeconds: 120,
  name: '', issuer: '', authorizationEndpoint: '', tokenEndpoint: '', jwksUri: '', clientId: '', clientSecret: '',
  scopes: 'openid email profile', emailClaim: 'email', linkByVerifiedEmail: true, allowLocalSignin: true,
};

/** Name and client id required; issuer and endpoints are https addresses; the secret is required on add only. */
export function validateProvider(d: ProviderDraft, adding: boolean): Record<string, string> {
  const e: Record<string, string> = {};
  if (!d.name.trim()) e['name'] = cfg.sso.nameRequired;
  if (d.protocol === 'saml2') {
    // C-01: the IdP entityID may be a URN; the SSO URL is https; the certificates come from the metadata (checked by the API)
    if (!d.issuer.trim()) e['issuer'] = cfg.sso.samlEntityIdRequired;
    if (!isHttpsUrl(d.authorizationEndpoint)) e['authorizationEndpoint'] = cfg.common.httpsUrl;
    if (adding && !(d.samlMetadataXml ?? '').trim()) e['samlMetadataXml'] = cfg.sso.samlMetadataRequired;
    return e;
  }
  for (const k of ['issuer', 'authorizationEndpoint', 'tokenEndpoint', 'jwksUri'] as const) if (!isHttpsUrl(d[k])) e[k] = cfg.common.httpsUrl;
  if (!d.clientId.trim()) e['clientId'] = cfg.sso.clientIdRequired;
  if (adding && !d.clientSecret) e['clientSecret'] = cfg.sso.secretRequired;
  return e;
}

const URL_FIELDS: { key: 'issuer' | 'authorizationEndpoint' | 'tokenEndpoint' | 'jwksUri'; label: string }[] = [
  { key: 'issuer', label: cfg.sso.issuer },
  { key: 'authorizationEndpoint', label: cfg.sso.authEndpoint },
  { key: 'tokenEndpoint', label: cfg.sso.tokenEndpoint },
  { key: 'jwksUri', label: cfg.sso.jwks },
];

/** ref-idn-idp-config (REF-IDN-002): OpenID Connect and, since C-01, SAML 2.0 providers (Identity addendum 2.2). */
@Component({
  selector: 'ww-sso-providers',
  imports: [FormsModule, RouterLink, StateBanner, SortHeader, ListFoot, EmptyState, StatusBadge, MainAction, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/settings">{{ c.settings.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.title }}</h1><p class="ww-sub">{{ s.intro }} @if (!canEdit) { <span class="ww-chip ww-chip--neutral">{{ readOnly }}</span> }</p></div>
      @if (!adding() && !editing()) { <ww-main-action [label]="s.add" [disabledReason]="canEdit ? '' : u.ssoReadOnly" (act)="add()" /> }
    </div>
    <div class="ww-banner ww-banner--info" role="note"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><p>{{ s.breakGlass }}</p></div></div>
    @if (form.summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ form.summary() }}</h2><p>{{ c.common.fixBelow }}</p></div></div> }
    <ww-state [error]="actionError()" [what]="s.what" (retry)="load()" />
    @if (loadError()) {
      <ww-state [error]="loadError()" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" (retry)="load()" />
    } @else if (rows(); as list) {
      @if (list.length === 0) {
        <ww-empty-state [title]="s.empty" [body]="s.emptyBody">
          @if (canEdit && !adding()) { <button type="button" class="ww-btn ww-btn--primary" (click)="add()">{{ s.add }}</button> }</ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th wwSort="name" [state]="sort" [label]="s.name"></th><th wwSort="protocol" [state]="sort" [label]="s.protocol"></th><th wwSort="issuer" [state]="sort" [label]="s.issuer"></th><th wwSort="clientId" [state]="sort" [label]="s.clientId"></th><th wwSort="secret" [state]="sort" [label]="s.secret"></th>
            <th wwSort="local" [state]="sort" [label]="s.local"></th><th wwSort="status" [state]="sort" [label]="s.status"></th><th wwSort="updated" [state]="sort" [label]="s.updated"></th>@if (canEdit) { <th scope="col">{{ s.actions }}</th> }</tr></thead>
          <tbody>@for (p of sorted(); track p.id) {
            <tr><td>{{ p.name }}</td><td>{{ p.protocol }}</td><td class="ww-mono">{{ p.issuer }}</td><td class="ww-mono">{{ p.clientId }}</td><td>{{ p.secretSet ? s.secretSet : s.secretNotSet }}</td>
              <td>{{ p.allowLocalSignin ? s.allowed : s.notAllowed }}</td>
              <td><ww-status-badge [label]="p.enabled ? s.enabled : s.disabled" [tone]="p.enabled ? 'success' : 'neutral'" /></td>
              <td>@if (p.updatedAt) { <time [attr.datetime]="p.updatedAt" [title]="p.updatedAt | exact">{{ p.updatedAt | friendly }}</time> } @else { {{ c.common.dash }} }</td>
              @if (canEdit) {
                <td class="ww-rowact"><button type="button" class="ww-btn ww-btn-sm" (click)="edit(p)">{{ c.common.edit }}</button>
                  <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="toggle(p)">{{ p.enabled ? s.disable : s.enable }}</button></td>
              }</tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="list.length" [total]="list.length" [noun]="u.nouns['providers']" />
      }
      @if (adding() || editing()) {
        <form data-ww-form="sso-save" class="ww-form ww-form--wide" (ngSubmit)="save()" novalidate>
          <h2>{{ editing() ? editTitle() : s.addTitle }}</h2>
          <fieldset class="ww-fieldset"><legend>{{ s.protocolLegend }}</legend>
            <div class="ww-radio"><input type="radio" id="pp-oidc" name="pp" value="oidc" [disabled]="!!editing()" [(ngModel)]="draft.protocol" (ngModelChange)="protocolChanged()" /><label for="pp-oidc">{{ s.oidc }}</label></div>
            <div class="ww-radio"><input type="radio" id="pp-saml2" name="pp" value="saml2" [disabled]="!!editing()" [(ngModel)]="draft.protocol" (ngModelChange)="protocolChanged()" /><label for="pp-saml2">{{ s.saml2 }}</label></div>
            @if (editing()) { <span class="ww-hint">{{ s.protocolFixed }}</span> }
          </fieldset>
          <div class="ww-grid2">
            <div class="ww-field" [class.is-invalid]="e()['name']"><label for="pn">{{ s.name }} <span class="ww-req">{{ req }}</span></label>
              <input class="ww-input" id="pn" name="pn" type="text" maxlength="200" [(ngModel)]="draft.name" aria-describedby="pn-e" />
              @if (e()['name']) { <span class="ww-error" id="pn-e">{{ e()['name'] }}</span> }</div>
          </div>
          @if (saml()) {
            <div class="ww-field" [class.is-invalid]="e()['samlMetadataXml']"><label for="psm">{{ s.samlMetadata }} <span class="ww-req">{{ editing() ? opt : req }}</span></label>
              <textarea class="ww-textarea ww-mono" id="psm" name="psm" rows="6" [(ngModel)]="draft.samlMetadataXml" aria-describedby="psm-h psm-e"></textarea>
              <span class="ww-hint" id="psm-h">{{ s.samlMetadataHint }}</span>
              @if (e()['samlMetadataXml']) { <span class="ww-error" id="psm-e">{{ e()['samlMetadataXml'] }}</span> }
              <div><button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="readMetadata()">{{ s.readMetadata }}</button></div></div>
            <div class="ww-grid2">
              <div class="ww-field" [class.is-invalid]="e()['issuer']"><label for="p-issuer">{{ s.samlEntityId }} <span class="ww-req">{{ req }}</span></label>
                <input class="ww-input ww-mono" id="p-issuer" name="p-issuer" type="text" [(ngModel)]="draft.issuer" aria-describedby="p-issuer-e" />
                @if (e()['issuer']) { <span class="ww-error" id="p-issuer-e">{{ e()['issuer'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="e()['authorizationEndpoint']"><label for="p-authorizationEndpoint">{{ s.samlSsoUrl }} <span class="ww-req">{{ req }}</span></label>
                <input class="ww-input ww-mono" id="p-authorizationEndpoint" name="p-authorizationEndpoint" type="url" [(ngModel)]="draft.authorizationEndpoint" aria-describedby="p-authorizationEndpoint-e" />
                @if (e()['authorizationEndpoint']) { <span class="ww-error" id="p-authorizationEndpoint-e">{{ e()['authorizationEndpoint'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="e()['samlNameIdFormat']"><label for="pnf">{{ s.samlNameIdFormat }} <span class="ww-req">{{ req }}</span></label>
                <select class="ww-select" id="pnf" name="pnf" [(ngModel)]="draft.samlNameIdFormat" aria-describedby="pnf-e">
                  @for (f of nameIdFormats; track f.value) { <option [value]="f.value">{{ f.label }}</option> }</select>
                @if (e()['samlNameIdFormat']) { <span class="ww-error" id="pnf-e">{{ e()['samlNameIdFormat'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="e()['emailClaim']"><label for="pec">{{ s.samlEmailAttribute }} <span class="ww-req">{{ opt }}</span></label>
                <input class="ww-input" id="pec" name="pec" type="text" [(ngModel)]="draft.emailClaim" aria-describedby="pec-e" />
                @if (e()['emailClaim']) { <span class="ww-error" id="pec-e">{{ e()['emailClaim'] }}</span> }</div>
              @if (!editing()) {
                <div class="ww-field" [class.is-invalid]="e()['clientId']"><label for="pc">{{ s.samlSpEntityIdOptional }} <span class="ww-req">{{ opt }}</span></label>
                  <input class="ww-input ww-mono" id="pc" name="pc" type="text" autocomplete="off" [(ngModel)]="draft.clientId" aria-describedby="pc-h pc-e" />
                  <span class="ww-hint" id="pc-h">{{ s.samlSpEntityIdHint }}</span>
                  @if (e()['clientId']) { <span class="ww-error" id="pc-e">{{ e()['clientId'] }}</span> }</div>
              }
            </div>
            <div class="ww-field"><span class="ww-label">{{ s.samlCertificates }}</span>
              @if (certificates().length) {
                <ul data-testid="saml-certificates">@for (c of certificates(); track c.fingerprintSha256) {
                  <li><span class="ww-mono">{{ c.fingerprintSha256 }}</span> <span class="ww-hint">{{ expires(c) }}</span></li> }</ul>
              } @else { <p class="ww-hint">{{ s.samlNoCertificates }}</p> }
              @if (e()['samlIdpCertificates']) { <span class="ww-error">{{ e()['samlIdpCertificates'] }}</span> }</div>
            @if (spInfo(); as sp) {
              <section class="ww-card" aria-labelledby="psp-h"><h3 id="psp-h">{{ s.samlSpTitle }}</h3>
                <dl class="ww-kv"><dt>{{ s.samlAcsUrl }}</dt><dd class="ww-mono">{{ sp.acsUrl }}</dd>
                  <dt>{{ s.samlSpEntityId }}</dt><dd class="ww-mono">{{ sp.spEntityId }}</dd>
                  <dt>{{ s.samlSpMetadata }}</dt><dd class="ww-mono">{{ sp.metadataUrl }}</dd></dl></section>
            }
          } @else {
          <div class="ww-grid2">
            @for (u of urlFields; track u.key) {
              <div class="ww-field" [class.is-invalid]="e()[u.key]"><label [for]="'p-' + u.key">{{ u.label }} <span class="ww-req">{{ req }}</span></label>
                <input class="ww-input" [id]="'p-' + u.key" [name]="'p-' + u.key" type="url" [(ngModel)]="draft[u.key]" [attr.aria-describedby]="'p-' + u.key + '-e'" />
                @if (e()[u.key]) { <span class="ww-error" [id]="'p-' + u.key + '-e'">{{ e()[u.key] }}</span> }</div>
            }
            <div class="ww-field" [class.is-invalid]="e()['clientId']"><label for="pc">{{ s.clientId }} <span class="ww-req">{{ req }}</span></label>
              <input class="ww-input" id="pc" name="pc" type="text" autocomplete="off" [(ngModel)]="draft.clientId" aria-describedby="pc-e" />
              @if (e()['clientId']) { <span class="ww-error" id="pc-e">{{ e()['clientId'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e()['clientSecret']"><label for="ps">{{ s.secret }} <span class="ww-req">{{ editing() ? opt : req }}</span></label>
              <input class="ww-input" id="ps" name="ps" type="password" autocomplete="new-password" [(ngModel)]="draft.clientSecret" aria-describedby="ps-h ps-e" />
              <span class="ww-hint" id="ps-h">{{ editing() ? s.secretEditHint : s.secretAddHint }} @if (editing()?.secretSet) { <b>{{ s.secretSet }}</b> }</span>
              @if (e()['clientSecret']) { <span class="ww-error" id="ps-e">{{ e()['clientSecret'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e()['scopes']"><label for="psc">{{ s.scopes }} <span class="ww-req">{{ opt }}</span></label>
              <input class="ww-input" id="psc" name="psc" type="text" [(ngModel)]="draft.scopes" aria-describedby="psc-e" />
              @if (e()['scopes']) { <span class="ww-error" id="psc-e">{{ e()['scopes'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e()['emailClaim']"><label for="pec">{{ s.emailClaim }} <span class="ww-req">{{ opt }}</span></label>
              <input class="ww-input" id="pec" name="pec" type="text" [(ngModel)]="draft.emailClaim" aria-describedby="pec-e" />
              @if (e()['emailClaim']) { <span class="ww-error" id="pec-e">{{ e()['emailClaim'] }}</span> }</div>
          </div>
          }
          <div class="ww-check"><input type="checkbox" id="plink" name="plink" [(ngModel)]="draft.linkByVerifiedEmail" /><label for="plink">{{ s.linkByEmail }}</label></div>
          <div class="ww-check"><input type="checkbox" id="plocal" name="plocal" [(ngModel)]="draft.allowLocalSignin" /><label for="plocal">{{ s.allowLocal }}</label></div>
          <div class="ww-field"><label for="pnote">{{ c.common.note }} <span class="ww-req">{{ opt }}</span></label>
            <textarea class="ww-textarea" id="pnote" name="pnote" maxlength="1000" [(ngModel)]="note" aria-describedby="pnote-h"></textarea><span class="ww-hint" id="pnote-h">{{ c.common.noteHint }}</span></div>
          <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ c.common.save }}</button><button class="ww-btn" type="button" (click)="cancel()">{{ c.common.cancel }}</button></div>
        </form>
      }
    } @else {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ loading }}</div>
    }
  `,
})
export class SsoProvidersPage implements OnInit {
  readonly c = cfg;
  readonly s = cfg.sso;
  readonly urlFields = URL_FIELDS;
  readonly req = en.common.required;
  readonly opt = en.common.optional;
  readonly readOnly = en.common.readOnly;
  readonly loading = fmt(cfg.common.loadingWhat, { what: cfg.sso.what });
  readonly session = inject(Session);
  private readonly api = inject(Api);
  readonly canEdit = this.session.can('organization.administer');
  readonly rows = signal<IdentityProviderView[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  readonly busy = signal(false);
  readonly adding = signal(false);
  readonly u = cfg.ux;
  readonly sort = new SortState('name');
  readonly sorted = computed(() => this.sort.apply(this.rows() ?? [], {
    name: (p) => p.name, protocol: (p) => p.protocol, issuer: (p) => p.issuer, clientId: (p) => p.clientId, secret: (p) => p.secretSet,
    local: (p) => p.allowLocalSignin, status: (p) => p.enabled, updated: (p) => p.updatedAt,
  }));
  readonly editing = signal<IdentityProviderView | null>(null);
  readonly form = new FormErrors();
  readonly e = this.form.err;
  draft: ProviderDraft = { ...EMPTY_PROVIDER };
  note = '';
  readonly nameIdFormats = SAML_NAME_ID_FORMATS;
  /** C-01: the protocol of the open form, as a signal so the OnPush template follows the radio. */
  readonly saml = signal(false);
  readonly certificates = signal<SamlCertificate[]>([]);
  readonly spInfo = signal<SamlSpInfo | null>(null);
  expires = (c: SamlCertificate) => fmt(cfg.sso.samlCertificateExpires, { date: c.notAfter.slice(0, 10) });
  time = (v: string | null) => when(v);
  editTitle = () => fmt(cfg.sso.editTitle, { name: this.editing()?.name ?? '' });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.actionError.set(null);
    try {
      this.rows.set(await this.api.get<IdentityProviderView[]>('/identity-providers'));
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  add(): void {
    this.editing.set(null);
    this.adding.set(true);
    this.draft = { ...EMPTY_PROVIDER };
    this.resetSaml(false);
    this.form.clear();
    setTimeout(() => document.getElementById('pn')?.focus());
  }

  edit(p: IdentityProviderView): void {
    this.adding.set(false);
    this.editing.set(p);
    const saml = p.protocol === 'saml2';
    this.draft = {
      protocol: saml ? 'saml2' : 'oidc', samlMetadataXml: '', samlNameIdFormat: p.samlNameIdFormat ?? SAML_PERSISTENT, samlClockSkewSeconds: p.samlClockSkewSeconds ?? 120,
      name: p.name, issuer: p.issuer, authorizationEndpoint: p.authorizationEndpoint ?? '', tokenEndpoint: p.tokenEndpoint ?? '', jwksUri: p.jwksUri ?? '', clientId: p.clientId,
      clientSecret: '', scopes: p.scopes, emailClaim: p.emailClaim, linkByVerifiedEmail: p.linkByVerifiedEmail, allowLocalSignin: p.allowLocalSignin,
    };
    this.resetSaml(saml, p.samlCertificates ?? []);
    if (saml) void this.loadSpInfo(p.id);
    this.form.clear();
    setTimeout(() => document.getElementById('pn')?.focus());
  }

  protocolChanged(): void {
    this.resetSaml(this.draft.protocol === 'saml2');
    this.form.clear();
  }

  private resetSaml(saml: boolean, certificates: SamlCertificate[] = []): void {
    this.saml.set(saml);
    this.certificates.set(certificates);
    this.spInfo.set(null);
  }

  private async loadSpInfo(id: string): Promise<void> {
    try {
      const info = await this.api.get<SamlSpInfo>(`/identity-providers/${id}/saml-sp-info`);
      if (this.editing()?.id === id) this.spInfo.set(info);
    } catch (x) {
      routeError(x, this.form, this.actionError);
    }
  }

  /** C-01 (2.2): the API reads the pasted metadata (nothing saved); the IdP entityID, SSO URL and fingerprints are filled from it. */
  async readMetadata(): Promise<void> {
    const xml = (this.draft.samlMetadataXml ?? '').trim();
    if (!xml) {
      this.form.set({ samlMetadataXml: cfg.sso.samlMetadataRequired });
      return;
    }
    this.busy.set(true);
    this.actionError.set(null);
    try {
      const preview = await this.api.post<SamlMetadataPreview>('/identity-providers/saml/parse-metadata', { metadataXml: xml });
      this.draft = { ...this.draft, issuer: preview.entityId, authorizationEndpoint: preview.ssoUrl,
        samlNameIdFormat: preview.nameIdFormats.find((f) => SAML_NAME_ID_FORMATS.some((k) => k.value === f) && f === SAML_PERSISTENT)
          ?? preview.nameIdFormats.find((f) => SAML_NAME_ID_FORMATS.some((k) => k.value === f)) ?? this.draft.samlNameIdFormat };
      this.certificates.set(preview.certificates);
      this.form.clear();
    } catch (x) {
      // a refused document (422 with a metadata_* code) is shown at the field; it is never saved
      if (x instanceof ApiError && x.status === 422) this.form.set({ samlMetadataXml: x.problem?.detail ?? cfg.sso.samlMetadataRequired });
      else routeError(x, this.form, this.actionError);
    } finally {
      this.busy.set(false);
    }
  }

  /** Cancel (or a save) closes the form and discards what was typed, so nothing is left unsaved. */
  cancel(): void {
    this.adding.set(false);
    this.editing.set(null);
    this.draft = { ...EMPTY_PROVIDER };
    this.resetSaml(false);
    this.form.clear();
    this.dirty.saved(); // review M2: only the form just used
  }

  async save(): Promise<void> {
    const ed = this.editing();
    if (this.form.set(validateProvider(this.draft, !ed))) return;
    const d = this.draft;
    if (d.protocol === 'saml2') {
      const samlBody = {
        name: d.name.trim(), protocol: 'saml2', samlMetadataXml: (d.samlMetadataXml ?? '').trim() || null, issuer: d.issuer.trim(),
        authorizationEndpoint: d.authorizationEndpoint.trim(), clientId: ed ? null : d.clientId.trim(), clientSecret: null,
        samlNameIdFormat: d.samlNameIdFormat || SAML_PERSISTENT, samlClockSkewSeconds: d.samlClockSkewSeconds ?? 120, emailClaim: d.emailClaim.trim() || 'email',
        linkByVerifiedEmail: d.linkByVerifiedEmail, allowLocalSignin: d.allowLocalSignin, rowVersion: ed?.rowVersion ?? null, note: this.note.trim() || null,
      };
      await this.run(() => (ed ? this.api.put(`/identity-providers/${ed.id}`, samlBody) : this.api.post('/identity-providers', samlBody)), fmt(cfg.ux.providerSaved, { name: samlBody.name }));
      return;
    }
    const body = {
      name: d.name.trim(), protocol: 'oidc', issuer: d.issuer.trim(), authorizationEndpoint: d.authorizationEndpoint.trim(), tokenEndpoint: d.tokenEndpoint.trim(),
      jwksUri: d.jwksUri.trim(), clientId: d.clientId.trim(), clientSecret: d.clientSecret ? d.clientSecret : null, scopes: d.scopes.trim() || 'openid email profile',
      emailClaim: d.emailClaim.trim() || 'email', linkByVerifiedEmail: d.linkByVerifiedEmail, allowLocalSignin: d.allowLocalSignin,
      rowVersion: ed?.rowVersion ?? null, note: this.note.trim() || null,
    };
    await this.run(() => (ed ? this.api.put(`/identity-providers/${ed.id}`, body) : this.api.post('/identity-providers', body)), fmt(cfg.ux.providerSaved, { name: body.name }));
  }

  async toggle(p: IdentityProviderView): Promise<void> {
    await this.run(() => this.api.post(`/identity-providers/${p.id}/${p.enabled ? 'disable' : 'enable'}`, { rowVersion: p.rowVersion, note: this.note.trim() || null }),
      p.enabled ? cfg.sso.disabledNotice : cfg.sso.enabledNotice);
  }

  private async run(call: () => Promise<unknown>, done: string): Promise<void> {
    this.busy.set(true);
    this.actionError.set(null);
    try {
      await call();
      // the secret is never kept in the page after a save; the list shows "Secret is set"
      this.cancel();
      this.note = '';
      this.saved.saved(done);
      this.rows.set(await this.api.get<IdentityProviderView[]>('/identity-providers'));
    } catch (x) {
      routeError(x, this.form, this.actionError);
    } finally {
      this.busy.set(false);
    }
  }
}
