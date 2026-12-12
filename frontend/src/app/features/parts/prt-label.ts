import { ChangeDetectionStrategy, Component, ElementRef, OnInit, effect, inject, signal, viewChild } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { CLIENT_OPERATION_HEADER, uuidv7 } from '../work-orders/client-id';
import { INVENTORY_FORMS, LabelDocument, codeOf, itemsOf, messageOf } from './parts-models';
import { prt } from './parts-strings';

/**
 * scr-prt-label (/parts/labels?partIds=..&binIds=..; INV-08, INV-09; data-ww-form prt-label): POST /inventory/labels { partIds, binIds,
 * formatId, copies } answers the print HTML (QR to /p/<code> plus Code 128) and ZPL. The HTML is shown in a sandboxed iframe (srcdoc set on
 * the element, no scripts allowed) with Print and a ZPL download. No print record is written (F9). Nothing selected: the empty state.
 */
@Component({
  selector: 'ww-prt-label',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.prt-frame{width:100%;min-height:480px;border:1px solid var(--ww-border);background:#fff}.prt-opts{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.parts }}</li><li><a routerLink="/parts">{{ c.parts }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-mainaction">
        <button type="button" class="ww-btn ww-btn--primary" [disabled]="!doc()" (click)="print()">{{ s.print }}</button>
        <button type="button" class="ww-btn" [disabled]="!doc()" (click)="downloadZpl()">{{ s.zpl }}</button>
      </div>
    </div>
    @if (!partIds.length && !binIds.length) {
      <div class="ww-empty"><h2>{{ s.none }}</h2><p>{{ s.noneBody }}</p><a class="ww-btn" routerLink="/parts">{{ s.back }}</a></div>
    } @else {
      <form class="ww-form ww-card prt-opts" [attr.data-ww-form]="formKey" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); prepare()" novalidate>
        @if (formats().length) {
          <div class="ww-field"><label for="prt-lbl-format">{{ s.format }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="prt-lbl-format" name="formatId" (change)="format.set($any($event.target).value)">
              <option value="" [selected]="!format()">{{ s.formatDefault }}</option>
              @for (fm of formats(); track fm.id) { <option [value]="fm.id" [selected]="format() === fm.id">{{ fm.name }}</option> }
            </select></div>
        }
        <div class="ww-field" [class.is-invalid]="!!copiesError()"><label for="prt-lbl-copies">{{ s.copies }} <span class="ww-req">{{ c.req }}</span></label>
          <input class="ww-input" id="prt-lbl-copies" name="copies" inputmode="numeric" [value]="copies()" (input)="copies.set($any($event.target).value)"
            [attr.aria-invalid]="copiesError() ? 'true' : null" [attr.aria-describedby]="copiesError() ? 'prt-lbl-copies-h prt-lbl-copies-e' : 'prt-lbl-copies-h'">
          <span class="ww-hint" id="prt-lbl-copies-h">{{ s.copiesHint }}</span>
          @if (copiesError(); as m) { <span class="ww-error" id="prt-lbl-copies-e">{{ m }}</span> }</div>
        <button type="submit" class="ww-btn" [disabled]="busy()">{{ s.prepare }}</button>
      </form>
      @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.failed }}</h2><p>{{ f }}</p></div></div> }
      @if (doc(); as d) {
        <p role="status">{{ fmtText(s.count, { n: d.labels }) }}</p>
        <iframe #frame class="prt-frame" [title]="s.previewTitle" sandbox="allow-same-origin allow-modals"></iframe>
      } @else if (busy()) { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div> }
    }
  `,
})
export class PrtLabel implements OnInit {
  readonly s = prt.label;
  readonly c = prt.common;
  readonly formKey = INVENTORY_FORMS.label;
  private readonly api = inject(Api);
  private readonly title = inject(Title);
  private readonly params = inject(ActivatedRoute).snapshot.queryParamMap;
  readonly partIds = (this.params.get('partIds') ?? '').split(',').map((x) => x.trim()).filter(Boolean);
  readonly binIds = (this.params.get('binIds') ?? '').split(',').map((x) => x.trim()).filter(Boolean);
  readonly frame = viewChild<ElementRef<HTMLIFrameElement>>('frame');
  readonly doc = signal<LabelDocument | null>(null);
  readonly formats = signal<{ id: string; name: string }[]>([]);
  readonly format = signal('');
  readonly copies = signal('1');
  readonly copiesError = signal<string | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);

  constructor() {
    // the server's HTML goes in as srcdoc on the element itself (an Angular [srcdoc] binding would sanitise away the SVG codes)
    effect(() => {
      const el = this.frame()?.nativeElement;
      const d = this.doc();
      if (el && d) el.srcdoc = d.content;
    });
  }

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    if (!this.partIds.length && !this.binIds.length) return;
    void this.api.get<unknown>('/labels/formats').then((b) => this.formats.set(itemsOf<{ id: string; name: string }>(b)), () => undefined);
    void this.prepare();
  }

  async prepare(): Promise<void> {
    if (this.busy()) return;
    const t = this.copies().trim();
    const n = Number(t);
    if (!/^\d+$/.test(t) || n < 1 || n > 20) {
      this.copiesError.set(this.s.copiesBad);
      return;
    }
    this.copiesError.set(null);
    this.failure.set(null);
    this.busy.set(true);
    try {
      this.doc.set(await this.api.post<LabelDocument>('/inventory/labels', { partIds: this.partIds, binIds: this.binIds, formatId: this.format() || null, copies: n },
        { [CLIENT_OPERATION_HEADER]: uuidv7() }));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.doc.set(null);
      this.failure.set(codeOf(x) === 'nothing_selected' ? this.s.noneBody : messageOf(x, this.s.failed));
    } finally {
      this.busy.set(false);
    }
  }

  print(): void {
    this.frame()?.nativeElement.contentWindow?.print();
  }

  downloadZpl(): void {
    const d = this.doc();
    if (!d) return;
    const url = URL.createObjectURL(new Blob([d.zpl], { type: 'text/plain;charset=utf-8' }));
    const a = document.createElement('a');
    a.href = url;
    a.download = 'labels.zpl';
    a.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }

  fmtText = (t: string, v: Record<string, string | number>) => fmt(t, v);
}
