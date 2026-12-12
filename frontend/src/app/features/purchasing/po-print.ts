import { ChangeDetectionStrategy, Component, ElementRef, OnInit, inject, signal, viewChild } from '@angular/core';
import { DomSanitizer, SafeResourceUrl, Title } from '@angular/platform-browser';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api } from '../../core/api';
import { fmt } from '../../core/i18n';
import { PurchaseOrderView } from './pur-models';
import { pur } from './pur-strings';

/**
 * scr-po-print (/purchasing/orders/:id/print; INV-24, PUR s.6.6): the server's HTML print view (GET .../print, text/html; no PDF library) in
 * a frame of the page, with "Print" (the browser print of the frame). The print view itself writes purchasing.export.created on the server.
 */
@Component({
  selector: 'ww-po-print',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.pur-frame{width:100%;min-height:70vh;border:1px solid var(--ww-border);border-radius:8px;background:#fff}.pur-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}`],
  template: `
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ heading() }}</h1></div>
      <div class="pur-acts"><button type="button" class="ww-btn ww-btn--primary" (click)="print()">{{ s.print }}</button>
        <a class="ww-btn" [routerLink]="['/purchasing/orders', id]">{{ s.back }}</a></div></div>
    <iframe #frame class="pur-frame" [src]="src" [title]="heading()"></iframe>
  `,
})
export class PoPrint implements OnInit {
  readonly s = pur.print;
  private readonly api = inject(Api);
  private readonly title = inject(Title);
  readonly id = inject(ActivatedRoute).snapshot.paramMap.get('id') ?? '';
  /** Same-origin API URL of the print document (the server's own HTML); trusted as a resource URL of this app. */
  readonly src: SafeResourceUrl = inject(DomSanitizer).bypassSecurityTrustResourceUrl(`/api/v1/purchasing/orders/${this.id}/print`);
  readonly number = signal('');
  readonly frame = viewChild<ElementRef<HTMLIFrameElement>>('frame');

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.api.get<PurchaseOrderView>(`/purchasing/orders/${this.id}`).then((po) => this.number.set(po.number), () => undefined);
  }

  heading = () => fmt(this.s.title, { number: this.number() });

  print(): void {
    this.frame()?.nativeElement.contentWindow?.print();
  }
}
