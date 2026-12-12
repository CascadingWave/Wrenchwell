import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { saf } from '../../core/strings/safety';
import { EmptyState } from '../../shell/table/empty-state';
import { PackNoticeComponent } from './pack-notice';

/** What a Safety route shows: its heading key and, for the empty library, the empty-state lines. */
export interface SafetyRouteData { noticeCode: string; heading: keyof typeof saf.pages; empty?: keyof typeof saf.pages; emptyBody?: keyof typeof saf.pages }

/**
 * Run 12 R1b (SAF-12 AC3; spec R1 section 6; F514): the frame of the screens under the lazy safety route family. Every procedure and lockout
 * route carries data.noticeCode and shows the applicability notice in force at the chosen site (ww-pack-notice) above its content. Run 12
 * R1e: the procedure screens have their own components (procedures.ts, procedure-detail.ts, procedure-print.ts); this frame stays for the
 * lockout records until R5 fills them, reading as empty, never as an error.
 */
@Component({
  selector: 'ww-safety-page',
  imports: [PackNoticeComponent, EmptyState],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ crumb }}</li><li aria-current="page">{{ heading }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ heading }}</h1>@if (intro) { <p class="ww-sub">{{ intro }}</p> }</div></div>
    <ww-pack-notice [noticeCode]="data.noticeCode" />
    @if (empty) { <ww-empty-state [title]="empty" [body]="emptyBody" /> }
  `,
})
export class SafetyPage {
  readonly data = inject(ActivatedRoute).snapshot.data as SafetyRouteData;
  readonly crumb = saf.common.crumb;
  readonly heading = saf.pages[this.data.heading];
  readonly intro = this.data.heading === 'procedures' ? saf.pages.proceduresIntro : '';
  readonly empty = this.data.empty ? saf.pages[this.data.empty] : '';
  readonly emptyBody = this.data.emptyBody ? saf.pages[this.data.emptyBody] : '';
}
