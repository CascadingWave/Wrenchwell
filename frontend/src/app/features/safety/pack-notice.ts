import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { packNotice } from '../../core/strings/pack-notice'; // Run 13 R1 (F4-FLT-08-3): shared by Safety and Fleet

/** One statement of a notice (an exclusion or the records-not-certify line), data marked counsel to confirm (S4). */
export interface PackNoticeStatement {
  code: string; text: string; counselToConfirm: boolean;
  /** Run 14 R1 (REF-01): 'statement' (default) or 'not_read' (drawn under "Sections not read"); absent from an older server = statement. */
  group?: string;
}

/** GET /packs/notices?siteId= (SAF-12): a notice in force at the site for a pack that is on there. */
export interface PackNotice {
  packId: string;
  packCode: string;
  packName: string;
  code: string;
  version: number;
  effectiveFrom: string;
  citation: string;
  textStatus: string;
  body: string | null;
  statements: PackNoticeStatement[];
  confirmed: boolean;
  /** Run 14 R1 (REF-01): what the pack switch turns on ("This switch turns on"); absent from an older server = none. */
  turnsOn?: { code: string; label: string }[] | null;
}

/**
 * Run 12 R1b (SAF-12 AC3, AC6; S4, S30): the applicability notice shown on every procedure and lockout screen (route data.noticeCode). It
 * reads the notices in force at the chosen site; a newer version not yet confirmed shows "Notice version N effective D: confirm" to a person
 * with configuration.edit (it never blocks the screen). The text is the pack's placeholder or the licensee's own; each statement is marked
 * counsel to confirm.
 */
@Component({
  selector: 'ww-pack-notice',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (notice(); as n) {
      <section class="ww-banner ww-banner--info" role="region" [attr.aria-label]="region(n)" data-testid="pack-notice">
        <span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
        <div>
          <h2>{{ s.title }}</h2>
          @if (n.body) { <p>{{ n.body }}</p> }
          @if (n.textStatus === 'placeholder') { <p class="ww-hint">{{ s.placeholder }}</p> }
          @for (g of groups(n); track g.label) {
            <p class="ww-sub">{{ g.label }}</p>
            <ul [attr.data-group]="g.code">@for (st of g.items; track st.code) {
              <li>{{ st.text }} @if (st.counselToConfirm) { <span class="ww-chip ww-chip--neutral">{{ s.counsel }}</span> }</li>
            }</ul>
          }
          @if (n.turnsOn?.length) {
            <p class="ww-sub">{{ s.turnsOn }}</p>
            <ul data-group="turns_on">@for (t of n.turnsOn ?? []; track t.code) { <li>{{ t.label }}</li> }</ul>
          }
          <p class="ww-hint">{{ reference(n) }}</p>
          @if (n.confirmed) {
            <p class="ww-hint">{{ confirmedLine(n) }}</p>
          } @else if (canEdit) {
            <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="confirm(n)">{{ confirmLine(n) }}</button>
          } @else {
            <p class="ww-hint">{{ s.confirmNeedsEdit }}</p>
          }
          @if (error()) { <p class="ww-error" role="alert">{{ s.confirmFailed }}</p> }
        </div>
      </section>
    } @else if (needSite()) {
      <p class="ww-muted">{{ s.pickSite }}</p>
    }
  `,
})
export class PackNoticeComponent {
  /** The notice code of the route (data.noticeCode). */
  readonly noticeCode = input.required<string>();
  /** The site whose notice is read; the site switcher's choice when not given. */
  readonly siteId = input<string | null>(null);
  readonly s = packNotice;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  readonly canEdit = this.session.can('configuration.edit');
  readonly notice = signal<PackNotice | null>(null);
  readonly busy = signal(false);
  readonly error = signal<ApiError | null>(null);
  private readonly site = computed(() => this.siteId() ?? (this.session.siteId() || null));
  readonly needSite = computed(() => this.site() === null);

  constructor() {
    effect(() => {
      const site = this.site();
      const code = this.noticeCode();
      void this.load(site, code);
    });
  }

  /** Run 14 R1 (REF-01): the statements in their groups (listed statements first, then "Sections not read"); empty groups are not drawn. */
  groups = (n: PackNotice) =>
    [{ code: 'statement', label: packNotice.statements, items: n.statements.filter((x) => x.group !== 'not_read') },
      { code: 'not_read', label: packNotice.notRead, items: n.statements.filter((x) => x.group === 'not_read') }].filter((g) => g.items.length);
  region = (n: PackNotice) => fmt(packNotice.region, { pack: n.packName });
  reference = (n: PackNotice) => fmt(packNotice.reference, { citation: n.citation });
  confirmLine = (n: PackNotice) => fmt(packNotice.confirmLine, { version: String(n.version), date: n.effectiveFrom });
  confirmedLine = (n: PackNotice) => fmt(packNotice.confirmed, { version: String(n.version), date: n.effectiveFrom });

  async load(site: string | null, code: string): Promise<void> {
    this.notice.set(null);
    if (!site) return;
    try {
      const list = await this.api.get<PackNotice[]>('/packs/notices', { siteId: site });
      this.notice.set((list ?? []).find((n) => n.code === code) ?? null);
    } catch {
      this.notice.set(null); // no notice in force at the site (404): nothing is shown
    }
  }

  async confirm(n: PackNotice): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    try {
      this.notice.set(await this.api.post<PackNotice>(`/packs/${n.packId}/notices/confirm`, { code: n.code, version: n.version, siteId: this.site() }));
    } catch (x) {
      this.error.set(x as ApiError);
    } finally {
      this.busy.set(false);
    }
  }
}
