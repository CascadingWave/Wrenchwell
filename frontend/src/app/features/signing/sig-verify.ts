import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { sg } from '../../core/strings/signing';
import { StateBanner } from '../../shell/ui';
import { when } from '../records/common';
import { AsSigned, VerifyResult, sentence } from './sig-models';

type Tab = 'verify' | 'as-signed';

/** The API base of a signature kind: a work order signature or a record (pack record, certification) signature. */
const BASES: Record<string, string> = { 'work-order': '/signatures', record: '/record-signatures' };

/**
 * scr-sig-verify (/audit/signatures/:kind/:id; PEN-19, K521, D38 audit.view): tabs "Verification" (Verify recomputes the hash; the result
 * label, hash, algorithm, record version, signer, meaning and time) and "As signed" (the signed content, read only; the legacy notice for a
 * signature made before Run 9). Missing content is never shown as verified (K521). No edit, delete or re-sign is offered.
 */
@Component({
  selector: 'ww-sig-verify',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.sv-tabs{display:flex;gap:var(--ww-s2);margin:0 0 var(--ww-s3)}.sv-tabs [aria-selected="true"]{font-weight:600;text-decoration:underline}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/audit/events">{{ v.crumb }}</a></li><li aria-current="page">{{ v.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ v.title }}</h1><p class="ww-sub">{{ v.intro }}</p></div></div>
    @if (!base()) { <div class="ww-empty"><h2>{{ c.notFound }}</h2><p>{{ v.kindUnknown }}</p></div> }
    @else {
      <div class="sv-tabs" role="tablist">
        <button type="button" class="ww-btn" role="tab" id="sv-tab-verify" [attr.aria-selected]="tab() === 'verify'" aria-controls="sv-panel" (click)="tab.set('verify')">{{ v.tabVerify }}</button>
        <button type="button" class="ww-btn" role="tab" id="sv-tab-signed" [attr.aria-selected]="tab() === 'as-signed'" aria-controls="sv-panel" (click)="tab.set('as-signed')">{{ v.tabAsSigned }}</button>
      </div>
      <ww-state [error]="loadError()" [what]="v.what" (retry)="load()" />
      <div class="ww-card" id="sv-panel" role="tabpanel" [attr.aria-labelledby]="tab() === 'verify' ? 'sv-tab-verify' : 'sv-tab-signed'">
        @if (tab() === 'verify') {
          @if (error(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
          <p><button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="verify()">{{ busy() ? v.verifying : v.verify }}</button></p>
          @if (result(); as r) {
            <dl class="ww-kv">
              <dt>{{ v.result }}</dt><dd><span class="ww-chip" [class.ww-chip--success]="r.result === 'verified'" [class.ww-chip--danger]="r.result !== 'verified'" role="status">{{ label(r.result) }}</span></dd>
              <dt>{{ v.hash }}</dt><dd><code>{{ r.hash }}</code></dd>
              <dt>{{ v.hashAlg }}</dt><dd><code>{{ r.hashAlg }}</code></dd>
              <dt>{{ v.version }}</dt><dd>{{ r.recordVersion ?? c.dash }}</dd>
              <dt>{{ v.signer }}</dt><dd>{{ r.signerName ?? signer() ?? c.dash }}</dd>
              <dt>{{ v.meaning }}</dt><dd>{{ r.meaning ?? meaning() ?? c.dash }}</dd>
              <dt>{{ v.signedAt }}</dt><dd>@if (r.signedAt ?? signedAt(); as at) { <time [attr.datetime]="at">{{ at ? whenOf(at) : c.dash }}</time> } @else { {{ c.dash }} }</dd>
            </dl>
          } @else { <p class="ww-muted">{{ v.notRun }}</p> }
        } @else {
          @if (asSigned(); as a) {
            @if (a.signedContent; as sc) {
              <dl class="ww-kv">
                <dt>{{ v.version }}</dt><dd>{{ a.recordVersion ?? sc['recordVersion'] ?? c.dash }}</dd>
                <dt>{{ v.hashAlg }}</dt><dd><code>{{ a.hashAlg }}</code></dd>
                @if (signer()) { <dt>{{ v.signer }}</dt><dd>{{ signer() }}</dd> }
                @if (meaning()) { <dt>{{ v.meaning }}</dt><dd>{{ meaning() }}</dd> }
                @if (sc['slotNo'] !== undefined && sc['slotNo'] !== null) { <dt>{{ v.slot }}</dt><dd>{{ sc['slotNo'] }}</dd> }
                @if (sc['status']) { <dt>{{ v.status }}</dt><dd>{{ sc['status'] }}</dd> }
                @if (signedAt(); as at) { <dt>{{ v.signedAt }}</dt><dd><time [attr.datetime]="at">{{ whenOf(at) }}</time></dd> }
              </dl>
              <h2>{{ v.fields }}</h2>
              @if (fieldRows().length) {
                <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" [attr.aria-label]="v.fields">
                  <thead><tr><th scope="col">{{ v.field }}</th><th scope="col">{{ v.value }}</th></tr></thead>
                  <tbody>@for (f of fieldRows(); track f.key) { <tr><td><code>{{ f.key }}</code></td><td>{{ f.value }}</td></tr> }</tbody></table></div>
              } @else { <p class="ww-muted">{{ v.none }}</p> }
            } @else {
              <div class="ww-banner ww-banner--warning" role="status"><span class="ww-banner-ico" aria-hidden="true">!</span><p>{{ a.notice || v.legacy }}</p></div>
            }
          } @else if (!loadError()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
        }
      </div>
    }
  `,
})
export class SigVerifyPage implements OnInit {
  readonly v = sg.verify;
  readonly c = sg.common;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly destroyRef = inject(DestroyRef);
  /** The API base of the route's kind ('' for an unknown kind); a signal so a route change re-renders this OnPush page. */
  readonly base = signal('');
  private id = '';
  readonly tab = signal<Tab>('verify');
  readonly asSigned = signal<AsSigned | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly result = signal<VerifyResult | null>(null);
  readonly error = signal<string | null>(null);
  readonly busy = signal(false);
  private readonly content = computed(() => this.asSigned()?.signedContent ?? null);
  readonly signer = computed(() => str(this.content()?.['signerName']));
  readonly meaning = computed(() => str(this.content()?.['meaningLabel']) ?? str(this.content()?.['meaningCode']));
  readonly signedAt = computed(() => str(this.content()?.['signedAt']));
  readonly fieldRows = computed(() => {
    const c = this.content();
    if (!c) return [];
    const f = c['fields'];
    const src = f && typeof f === 'object' && !Array.isArray(f) ? (f as Record<string, unknown>) : {};
    return Object.entries(src).map(([key, value]) => ({ key, value: value === null || value === undefined ? sg.common.dash : typeof value === 'object' ? JSON.stringify(value) : String(value) }));
  });
  whenOf = (at: string) => when(at);
  label = (r: string) => sg.results[r] ?? r;

  ngOnInit(): void {
    const sub = this.route.paramMap.subscribe((p) => {
      this.base.set(BASES[p.get('kind') ?? ''] ?? '');
      this.id = p.get('id') ?? '';
      // Run 9 R3-FIX2 Z4: another signature: nothing of the previous one is shown while its own read is pending (or for an unknown kind)
      this.asSigned.set(null);
      this.loadError.set(null);
      this.result.set(null);
      this.error.set(null);
      if (this.base()) void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  /** The as-signed content, tied to the signature it was asked for (Run 9 R3-FIX2 Z4: a late answer for a signature left behind is ignored). */
  async load(): Promise<void> {
    this.loadError.set(null);
    const url = `${this.base()}/${this.id}/as-signed`;
    const mine = () => url === `${this.base()}/${this.id}/as-signed`;
    try {
      const a = await this.api.get<AsSigned>(url);
      if (mine()) this.asSigned.set(a);
    } catch (e) {
      if (mine()) this.loadError.set(e as ApiError);
    }
  }

  async verify(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set(null);
    const url = `${this.base()}/${this.id}/verify`;
    const mine = () => url === `${this.base()}/${this.id}/verify`;
    try {
      const r = await this.api.post<VerifyResult>(url, {});
      if (mine()) this.result.set(r);
    } catch (e) {
      if (mine()) this.error.set(sentence(e, sg.common.failed));
    } finally {
      this.busy.set(false);
    }
  }
}

function str(v: unknown): string | null {
  return typeof v === 'string' && v ? v : null;
}
