import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { prm } from '../../core/strings/prm';
import { StateBanner } from '../../shell/ui';
import { labelOf } from '../pack-records/pack-models';
import { PermitPrintView, entryText } from './permit-models';

/**
 * Run 12 R2d (SAF-48 AC5; spec R2 section 6): scr-prm-print (/permits/:id/print, work_orders.view). The print model as the server builds it
 * (GET /permits/{id}/print, audited printed per read): the permit, version, status and site times with the zone named, the fields, the
 * entries after signing, the signatures, and the QR code of the permit (the server's own SVG label, GET /labels/permits/{id}, shown as an
 * image so nothing in it runs) with the path it opens written beside it. One column at phone width (tables scroll in their wrapper); the
 * print stylesheet hides the actions and the breadcrumb.
 */
@Component({
  selector: 'ww-permit-print',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0}
    .pp-head{display:flex;flex-wrap:wrap;gap:var(--ww-s3);justify-content:space-between;align-items:flex-start}
    .pp-actions{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}
    .pp-qr{display:flex;flex-direction:column;align-items:flex-start;gap:var(--ww-s1);max-width:100%}
    .pp-qr img{width:144px;height:144px;max-width:100%;background:var(--ww-surface, transparent)}
    .pp-qr code{overflow-wrap:anywhere}
    @media print{.pp-actions,.ww-crumbs{display:none}.ww-card{break-inside:avoid}}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/permits">{{ c.crumb }}</a></li><li><a [routerLink]="['/permits', id]">{{ sheet()?.permitNumber || sheet()?.templateName || c.dash }}</a></li>
      <li aria-current="page">{{ s.title }}</li></ol></nav>
    <ww-state [error]="error()" [what]="s.title" (retry)="load()" />
    @if (sheet(); as x) {
      <div class="pp-head">
        <div><h1 id="page-h" tabindex="-1">{{ x.templateName }}@if (x.permitNumber) { {{ x.permitNumber }} }</h1>
          <p class="ww-sub">{{ statusLabel(x.status) }}@if (x.versionNo) { - {{ versionLine(x) }} }@if (x.siteName) { - {{ x.siteName }} }</p>
          @if (x.hardStop) { <p class="ww-hint">{{ s.hardStop }}</p> }
          @if (x.issuedAtLocal) { <p>{{ line(s.issued, x.issuedAtLocal) }}</p> }
          @if (x.expiresAtLocal) { <p>{{ line(s.ends, x.expiresAtLocal) }}</p> }
          @if (x.cancelledAtLocal) { <p>{{ line(s.cancelled, x.cancelledAtLocal) }}</p> }
          @if (x.cancelReason) { <p>{{ reasonLine(x.cancelReason) }}</p> }
        </div>
        <figure class="pp-qr" data-testid="prm-qr">
          <img [src]="qrSrc()" [alt]="qrAlt(x)" width="144" height="144" />
          <figcaption>{{ s.qr }}: <code data-testid="prm-qr-target">{{ x.qrTarget }}</code></figcaption>
        </figure>
      </div>
      <div class="pp-actions"><button type="button" class="ww-btn" (click)="printNow()">{{ s.printNow }}</button><a class="ww-btn" [routerLink]="['/permits', id]">{{ s.back }}</a></div>
      <section class="ww-card" aria-labelledby="pp-f"><h2 id="pp-f">{{ s.fields }}</h2>
        @if (x.fields.length) {
          <dl class="ww-kv">@for (f of x.fields; track f.key) { <dt>{{ f.label }}</dt><dd>{{ f.value || c.dash }}</dd> }</dl>
        } @else { <p class="ww-muted">{{ s.none }}</p> }
      </section>
      <section class="ww-card" aria-labelledby="pp-e"><h2 id="pp-e">{{ s.entries }}</h2>
        @if (x.entries.length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.entries }}</caption>
            <thead><tr><th scope="col">{{ d.entryField }}</th><th scope="col">{{ d.entryValue }}</th><th scope="col">{{ d.tester }}</th><th scope="col">{{ d.enteredBy }}</th></tr></thead>
            <tbody>@for (e of x.entries; track e.id) {
              <tr><td>{{ fieldLabel(x, e.fieldKey) }} #{{ e.entrySeq }}</td><td>{{ text(e.value) }}</td><td>{{ e.testerLabel ?? c.dash }}</td><td>{{ e.enteredByName ?? c.dash }}</td></tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ s.none }}</p> }
      </section>
      <section class="ww-card" aria-labelledby="pp-s"><h2 id="pp-s">{{ s.signatures }}</h2>
        @if (x.signatures.length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.signatures }}</caption>
            <thead><tr><th scope="col">{{ d.slot }}</th><th scope="col">{{ d.meaning }}</th><th scope="col">{{ d.signer }}</th><th scope="col">{{ d.signedAt }}</th></tr></thead>
            <tbody>@for (g of x.signatures; track g.slotNo) {
              <tr><td>{{ g.slotNo }}</td><td>{{ g.meaning }}</td><td>{{ g.signerName ?? c.dash }}</td><td>{{ g.signedAtLocal ?? c.dash }}</td></tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ s.none }}</p> }
      </section>
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class PermitPrintPage implements OnInit {
  readonly s = prm.print;
  readonly d = prm.detail;
  readonly c = prm.common;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly destroyRef = inject(DestroyRef);
  id = '';
  readonly sheet = signal<PermitPrintView | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly qrSrc = computed(() => `/api/v1/labels/permits/${this.sheet()?.permitId ?? this.id}`);
  statusLabel = (st: string) => prm.statuses[st] ?? st;
  versionLine = (x: PermitPrintView) => fmt(this.s.version, { n: x.versionNo ?? '' });
  line = (template: string, time: string) => fmt(template, { time });
  reasonLine = (reason: string) => fmt(this.s.reason, { reason });
  qrAlt = (x: PermitPrintView) => fmt(this.s.qrFor, { target: x.qrTarget });
  text = (v: unknown) => entryText(v) || this.c.dash;
  fieldLabel = (x: PermitPrintView, key: string) => x.fields.find((f) => f.key === key)?.label ?? labelOf(key);

  ngOnInit(): void {
    const sub = this.route.paramMap.subscribe((pm) => {
      this.id = pm.get('id') ?? '';
      void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.sheet.set(null);
    try {
      this.sheet.set(await this.api.get<PermitPrintView>(`/permits/${this.id}/print`));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }

  printNow(): void {
    window.print();
  }
}
