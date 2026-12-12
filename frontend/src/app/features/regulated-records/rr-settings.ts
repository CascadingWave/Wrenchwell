import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { rr } from '../../core/strings/regulated-records';
import { StateBanner } from '../../shell/ui';
import { ExactPipe } from '../../shell/when';
import { rr2 } from '../../core/strings/regulated-records-r2';
import { RrSigningSettings } from './rr-settings-r2'; // Run 15 R2 (F1605, C4, C5)
import { Session } from '../../core/session';
import { rr3 } from '../../core/strings/regulated-records-r3';
import { rr4 } from '../../core/strings/regulated-records-r4';
import { RR_REPORTS } from './rr-models-r4';

/** One notice statement (the pack's data; marked counsel to confirm when the content says so). */
export interface RrStatement { code: string; text: string; counselToConfirm: boolean; group: string | null }

/** The settings read as this screen draws it (normalized from GET /api/v1/regulated-records/settings). */
export interface RrSettings {
  notice: { code: string; version: string; effectiveFrom: string | null; citation: string | null; textStatus: string | null; statements: RrStatement[] } | null;
  turnsOn: { code: string; label: string }[];
  content: { id: string | null; version: string; citation: string | null; effectiveFrom: string | null; status: string | null } | null;
  confirmed: { code: string; version: string }[];
  switchState: { state: string | null; reason: string | null; changedAt: string | null; changedByName: string | null } | null;
}

type Obj = Record<string, unknown>;
const obj = (v: unknown): Obj | null => (v && typeof v === 'object' && !Array.isArray(v) ? (v as Obj) : null);
/** The first present value of the keys (camelCase first, the snake_case spelling accepted too). */
const pick = (o: Obj | null, ...keys: string[]): unknown => {
  if (!o) return undefined;
  for (const k of keys) if (o[k] !== undefined && o[k] !== null) return o[k];
  return undefined;
};
const str = (v: unknown): string | null => (v === undefined || v === null || v === '' ? null : String(v));
const list = (v: unknown): unknown[] => (Array.isArray(v) ? v : []);

/**
 * Run 15 R1 (REC-01): the settings answer normalized. The nesting of the answer is the backend's (QA seam Q3 reads it by text), so the notice,
 * the content version, the confirmations and the switch are each read from their object (or the top level), in camelCase or snake_case.
 */
export function normalizeSettings(body: unknown): RrSettings {
  const b = obj(body) ?? {};
  const n = obj(pick(b, 'notice', 'noticeInForce', 'notice_in_force'));
  const notice = n ? {
    code: str(pick(n, 'code')) ?? '',
    version: str(pick(n, 'version')) ?? '',
    effectiveFrom: str(pick(n, 'effectiveFrom', 'effective_from')),
    citation: str(pick(n, 'citation')),
    textStatus: str(pick(n, 'textStatus', 'text_status')),
    statements: list(pick(n, 'statements')).map((x) => {
      const s = obj(x);
      return s ? { code: str(pick(s, 'code')) ?? '', text: str(pick(s, 'text')) ?? '', counselToConfirm: pick(s, 'counselToConfirm', 'counsel_to_confirm') === true, group: str(pick(s, 'group')) }
        : { code: String(x), text: String(x), counselToConfirm: false, group: null };
    }).filter((s) => s.text !== ''),
  } : null;
  const turnsOn = list(pick(n, 'turnsOn', 'turns_on') ?? pick(b, 'turnsOn', 'turns_on')).map((x) => {
    const t = obj(x);
    return t ? { code: str(pick(t, 'code')) ?? '', label: str(pick(t, 'label')) ?? str(pick(t, 'code')) ?? '' } : { code: String(x), label: String(x) };
  }).filter((t) => t.label !== '');
  const c = obj(pick(b, 'contentVersion', 'content_version', 'pinnedContentVersion', 'pinned_content_version', 'content'));
  const content = c ? {
    id: str(pick(c, 'id')), version: str(pick(c, 'version')) ?? '', citation: str(pick(c, 'citation')),
    effectiveFrom: str(pick(c, 'effectiveFrom', 'effective_from')), status: str(pick(c, 'contentStatus', 'content_status', 'status')),
  } : null;
  const confirmed = list(pick(b, 'confirmedNotices', 'confirmed_notices', 'confirmedNoticeVersions', 'confirmed_notice_versions', 'noticeConfirmations', 'notice_confirmations'))
    .map((x) => {
      const k = obj(x);
      return k ? { code: str(pick(k, 'code', 'noticeCode', 'notice_code')) ?? '', version: str(pick(k, 'version', 'noticeVersion', 'notice_version')) ?? '' } : { code: '', version: String(x) };
    });
  const sw = obj(pick(b, 'switch', 'switchState', 'switch_state'));
  const switchState = sw ? {
    state: str(pick(sw, 'state', 'effectiveState', 'effective_state')), reason: str(pick(sw, 'reason', 'changeReason', 'change_reason')),
    changedAt: str(pick(sw, 'changedAt', 'changed_at', 'since')), changedByName: str(pick(sw, 'changedByName', 'changed_by_name')),
  } : null;
  return { notice, turnsOn, content, confirmed, switchState };
}

/**
 * Run 15 R1 (REC-01, spec 4.1): /regulated-records/settings (configuration.view): the notice in force (code, version, effective date,
 * citation, text status and its statements as the pack's data), what the switch turns on, the pinned content version, the confirmed notice
 * versions and the switch with its reason. Read only. A 404 (the pack is off for the organization) shows the not-available state. The screen
 * makes no claim that anything meets a regulation: it shows the notice statements as data.
 */
@Component({
  selector: 'ww-rr-settings',
  imports: [RouterLink, StateBanner, ExactPipe, RrSigningSettings],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/settings">{{ s.crumbAdmin }}</a></li><li><a routerLink="/admin/packs">{{ s.crumbPacks }}</a></li>
      <li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="rr-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ intro }}</p></div></div>
    @if (error(); as e) {
      @if (e.kind === 'not-found' || e.kind === 'denied') {
        <div class="ww-empty" data-testid="rr-unavailable"><h2>{{ s.unavailableTitle }}</h2><p>{{ s.unavailableBody }}</p>
          <a class="ww-btn" routerLink="/admin/packs">{{ s.openPacks }}</a></div>
      } @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (v(); as x) {
      <section class="ww-card" aria-labelledby="rr-notice-h" data-testid="rr-notice">
        <h2 id="rr-notice-h">{{ s.notice }}</h2>
        @if (x.notice; as n) {
          <dl class="ww-kv">
            <dt>{{ s.code }}</dt><dd>{{ n.code || s.dash }}</dd>
            <dt>{{ s.version }}</dt><dd>{{ n.version || s.dash }}</dd>
            <dt>{{ s.effectiveFrom }}</dt><dd>{{ n.effectiveFrom ?? s.dash }}</dd>
            <dt>{{ s.citation }}</dt><dd>{{ n.citation ?? s.dash }}</dd>
            <dt>{{ s.textStatus }}</dt><dd>{{ n.textStatus ?? s.dash }}</dd>
          </dl>
          @if (n.statements.length) {
            <h3>{{ s.statements }}</h3>
            <ul data-testid="rr-statements">@for (st of n.statements; track $index) {
              <li [attr.data-group]="st.group">{{ st.text }} @if (st.counselToConfirm) { <span class="ww-chip ww-chip--neutral">{{ s.counsel }}</span> }</li>
            }</ul>
          }
        } @else { <p class="ww-muted">{{ s.noNotice }}</p> }
      </section>
      <section class="ww-card" aria-labelledby="rr-on-h" data-testid="rr-turns-on">
        <h2 id="rr-on-h">{{ s.turnsOn }}</h2>
        @if (x.turnsOn.length) { <ul>@for (t of x.turnsOn; track $index) { <li [attr.data-code]="t.code">{{ t.label }}</li> }</ul> }
        @else { <p class="ww-muted">{{ s.none }}</p> }
      </section>
      <section class="ww-card" aria-labelledby="rr-cv-h" data-testid="rr-content">
        <h2 id="rr-cv-h">{{ s.content }}</h2>
        @if (x.content; as c) {
          <dl class="ww-kv">
            <dt>{{ s.version }}</dt><dd>{{ c.version || s.dash }}</dd>
            <dt>{{ s.effectiveFrom }}</dt><dd>{{ c.effectiveFrom ?? s.dash }}</dd>
            <dt>{{ s.citation }}</dt><dd>{{ c.citation ?? s.dash }}</dd>
            <dt>{{ s.contentStatus }}</dt><dd>{{ c.status ?? s.dash }}</dd>
          </dl>
        } @else { <p class="ww-muted">{{ s.noContent }}</p> }
      </section>
      <!-- Run 15 R2 (F1605, C4, C5): the signing settings with their drafts, the step-up modes, the signers without an identity check, the letter -->
      <ww-rr-signing-settings [body]="raw()" (changed)="load()" />
      <!-- Run 15 R3 (F1649, E2): the credential and access review policy values, same draft and approval controls -->
      <ww-rr-signing-settings section="policy" [body]="raw()" (changed)="load()" />
      <!-- Run 15 R4 (spec 3.2, 4.2, 4.6, 4.7): the policy acknowledgment and signing statement keys, the system classification with its cited sections -->
      <ww-rr-signing-settings section="ack" [body]="raw()" (changed)="load()" />
      <ww-rr-signing-settings section="classification" [body]="raw()" (changed)="load()" />
      <!-- Run 15 R4 (REC-57, spec 4.8): the regulated records reports open in the report screen; each person's own policies -->
      <section class="ww-card" aria-labelledby="rr-rp-h" data-testid="rr-reports">
        <h2 id="rr-rp-h">{{ r4.title }}</h2>
        <ul>
          <li><a routerLink="/regulated-records/policies">{{ r4.policies }}</a></li>
          @if (reports) {
            @for (c of reportCodes; track c) { <li><a [routerLink]="['/reports/compliance', c]">{{ r4.titles[c] }}</a></li> }
          }
        </ul>
        @if (reports) { <p class="ww-hint">{{ r4.intro }}</p> }
      </section>
      <!-- Run 15 R3: the credential and signed-record screens of this area, each shown to the people its route admits -->
      @if (admin || reports) {
        <section class="ww-card" aria-labelledby="rr-tools-h" data-testid="rr-tools">
          <h2 id="rr-tools-h">{{ t.title }}</h2>
          <ul>
            @if (admin) {
              <li><a routerLink="/regulated-records/signing-locks">{{ t.locks }}</a></li>
              <li><a routerLink="/regulated-records/credential-requests">{{ t.requests }}</a></li>
              <li><a routerLink="/regulated-records/credential-checks">{{ t.checks }}</a></li>
              <li><a routerLink="/regulated-records/access-review">{{ t.review }}</a></li>
            }
            @if (reports) { <li><a routerLink="/regulated-records/signatures">{{ t.signatures }}</a></li> }
          </ul>
        </section>
      }
      <section class="ww-card" aria-labelledby="rr-cf-h" data-testid="rr-confirmed">
        <h2 id="rr-cf-h">{{ s.confirmed }}</h2>
        @if (x.confirmed.length) { <ul>@for (k of x.confirmed; track $index) { <li>{{ confirmedLine(k) }}</li> }</ul> }
        @else { <p class="ww-muted">{{ s.none }}</p> }
      </section>
      <section class="ww-card" aria-labelledby="rr-sw-h" data-testid="rr-switch">
        <h2 id="rr-sw-h">{{ s.switch }}</h2>
        <dl class="ww-kv">
          <dt>{{ s.state }}</dt><dd>{{ stateLabel(x.switchState?.state ?? null) }}</dd>
          <dt>{{ s.reason }}</dt><dd>{{ x.switchState?.reason ?? s.dash }}</dd>
          @if (x.switchState?.changedAt; as at) { <dt>{{ s.changed }}</dt><dd><time [attr.datetime]="at">{{ at | exact }}</time> {{ x.switchState?.changedByName ?? '' }}</dd> }
        </dl>
      </section>
    } @else {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ s.loading }}</div>
    }
  `,
})
export class RegulatedRecordsSettingsPage implements OnInit {
  readonly s = rr.settings;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  readonly t = rr3.tools;
  readonly r4 = rr4.reports;
  readonly reportCodes = RR_REPORTS;
  readonly admin = this.session.can('users.administer');
  readonly reports = this.session.can('reports.view');
  readonly v = signal<RrSettings | null>(null);
  /** Run 15 R2: the settings answer as it came (the R2 sections read their parts from it). */
  readonly raw = signal<unknown>(null);
  readonly intro = rr2.settings.intro;
  readonly error = signal<ApiError | null>(null);
  confirmedLine = (k: { code: string; version: string }) => (k.code ? fmt(rr.settings.confirmedLine, { code: k.code, version: k.version }) : k.version);
  stateLabel = (st: string | null) => (st === 'on' ? rr.settings.on : st === 'off' ? rr.settings.off : (st ?? rr.settings.dash));

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const body = await this.api.get<unknown>('/regulated-records/settings');
      this.raw.set(body);
      this.v.set(normalizeSettings(body));
    } catch (x) {
      this.error.set(x instanceof ApiError ? x : null);
      if (!(x instanceof ApiError)) throw x;
    }
  }
}
