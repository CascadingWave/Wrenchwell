import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { saf } from '../../core/strings/safety';
import { StateBanner } from '../../shell/ui';
import { EmptyState } from '../../shell/table/empty-state';
import { StatusBadge, Tone } from '../../shell/table/status-badge';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { WoQr } from '../work-orders/wo-qr';
import { itemsOf, labelOf, refusal } from '../pack-records/pack-models';
import { PackNoticeComponent } from './pack-notice';
import { NOTICE_CODE } from './safety-models';
import { SafetyNav } from './safety-nav';
import { reportSite } from './safety-lists';

/** The inspection record type the Safety register and certificate open (the pack's own screens; the generic pack record code names no type, F750). */
export const INSPECTION_TYPE = 'lockout_inspection';

/** The register report (RPT-16; ComplianceReports cmp_lockout_inspections, source pack_review_register) run through the report runner API. */
export const REGISTER_REPORT = 'cmp_lockout_inspections';

/** One row of RPT-16 (the server's columns; id is the procedure document). */
export interface RegisterRow {
  id: string;
  siteId: string;
  siteName: string | null;
  procedureIdentifier: string;
  status: string;
  lastInspectionDate: string | null;
  nextDue: string | null;
  hardMaximumDate: string | null;
  inspector: string | null;
  openDeviations: number;
}

interface RegisterRun {
  rows: RegisterRow[];
  total?: number;
  summary?: Record<string, unknown> | null;
}

/** GET /pack-records/{id}/certificate (InspectionCertificateView). */
export interface InspectionCertificate {
  recordId: string;
  procedureIdentifier: string | null;
  revisionNo: number | null;
  equipment: string[];
  inspectionDate: string | null;
  employees: string[];
  pendingCount: number;
  performedBy: string | null;
  method: string | null;
  result: string | null;
  openDeviationsAtCertification: number;
  signerName: string;
  meaning: string;
  level: string;
  hash: string;
  hashAlg: string;
  layoutVersion: number | null;
  signedAt: string;
  status: string;
}

const TONES: Record<string, Tone> = { overdue: 'danger', never_inspected: 'danger', due_soon: 'warning', event_triggered: 'info', current: 'success' };

/** The record a certificate's QR opens (the generic pack record detail of the inspection). */
export function certificateTarget(origin: string, recordId: string): string {
  return `${origin.replace(/\/+$/, '')}/records/pack/${INSPECTION_TYPE}/${recordId}`;
}

/**
 * Run 12 R3 (SAF-33, RPT-16; spec R3 sections 3.6 and 6; F727, F744): scr-saf-inspections (/safety/inspections, reports.view; a Safety sub-nav
 * entry, never a shell menu item). The lockout inspection register of one site (Run 12 R1g D2: the shell's site, else the person's first;
 * never asked without a site) through the report runner API: the procedure (opens it), the status with its five states, the last inspection,
 * the next due, the hard maximum, the inspector and the open deviations. New inspection (pack_records.create) opens the generic new pack
 * record form of the inspection type for that procedure and site.
 */
@Component({
  selector: 'ww-safety-inspections',
  imports: [RouterLink, StateBanner, EmptyState, StatusBadge, SafetyNav, PackNoticeComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-safety-nav />
    <ww-pack-notice [noticeCode]="notice" />
    <form role="search" class="ww-form" [attr.aria-label]="c.filter" (submit)="$event.preventDefault(); load()" novalidate>
      <div class="ww-field"><label for="ir-site">{{ c.site }}</label>
        <select class="ww-select" id="ir-site" name="siteId" (change)="siteId.set($any($event.target).value); load()">
          @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="siteId() === x.id">{{ x.name }}</option> }
        </select></div>
    </form>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (notSetUp()) { <ww-empty-state [title]="s.notSetUp" [body]="s.notSetUpBody" /> }
    @else if (rows(); as list) {
      @if (!list.length) { @if (!siteId()) { <ww-empty-state [title]="c.noSite" [body]="c.noSiteBody" /> } @else { <ww-empty-state [title]="s.none" [body]="s.noneBody" /> } }
      @else {
        @if (summaryLine(); as line) { <p class="ww-hint" role="status">{{ line }}</p> }
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.procedure }}</th><th scope="col">{{ s.status }}</th><th scope="col">{{ s.last }}</th><th scope="col">{{ s.next }}</th>
            <th scope="col">{{ s.hardMax }}</th><th scope="col">{{ s.inspector }}</th><th scope="col">{{ s.deviations }}</th>@if (canCreate) { <th scope="col"><span class="ww-sr">{{ s.action }}</span></th> }</tr></thead>
          <tbody>@for (r of list; track r.id + r.siteId) {
            <tr [attr.data-ww-register]="r.id"><td><a class="ww-rec" [routerLink]="['/safety/procedures', r.id]">{{ r.procedureIdentifier || c.dash }}</a></td>
              <td><ww-status-badge [label]="statusLabel(r.status)" [tone]="tone(r.status)" /></td>
              <td>{{ r.lastInspectionDate ?? c.dash }}</td><td>{{ r.nextDue ?? c.dash }}</td><td>{{ r.hardMaximumDate ?? c.dash }}</td>
              <td>{{ r.inspector ?? c.dash }}</td><td>{{ r.openDeviations }}</td>
              @if (canCreate) { <td><a class="ww-btn ww-btn-sm" [routerLink]="newLink" [queryParams]="newQuery(r)" [attr.aria-label]="newName(r)">{{ s.newInspection }}</a></td> }</tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class InspectionRegisterPage implements OnInit {
  readonly s = saf.register;
  readonly c = saf.common;
  readonly notice = NOTICE_CODE;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  readonly canCreate = this.session.can('pack_records.create');
  readonly siteId = signal(reportSite(this.session)); // Run 12 R1g (D2, F656)
  readonly rows = signal<RegisterRow[] | null>(null);
  readonly summary = signal<Record<string, unknown> | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly notSetUp = signal(false);
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly newLink = `/records/pack/${INSPECTION_TYPE}/new`;
  private seq = 0;
  statusLabel = (code: string) => this.s.statuses[code] ?? labelOf(code);
  tone = (code: string): Tone => TONES[code] ?? 'neutral';
  newQuery = (r: RegisterRow) => ({ procedure: r.id, siteId: r.siteId || this.siteId(), title: fmt(this.s.newTitle, { procedure: r.procedureIdentifier }) });
  newName = (r: RegisterRow) => fmt(this.s.newInspectionName, { procedure: r.procedureIdentifier });
  summaryLine = () => {
    const x = this.summary();
    if (!x) return '';
    const n = (k: string) => (typeof x[k] === 'number' ? (x[k] as number) : 0);
    return fmt(this.s.summary, { overdue: n('overdue'), never: n('neverInspected'), soon: n('dueSoon'), open: n('openDeviations') });
  };

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    const seq = ++this.seq;
    this.error.set(null);
    this.notSetUp.set(false);
    this.rows.set(null);
    if (!this.siteId()) {
      this.summary.set(null);
      this.rows.set([]); // no site of the person's own: never asked without one (D2)
      return;
    }
    try {
      const run = await this.api.get<RegisterRun>(`/reports/compliance/${REGISTER_REPORT}`, { siteId: this.siteId() });
      if (seq !== this.seq) return;
      this.summary.set(run?.summary ?? null);
      this.rows.set(itemsOf<RegisterRow>(run?.rows ?? []));
    } catch (e) {
      if (seq !== this.seq) return;
      const x = e as ApiError;
      // a register that is not set up (the pack is off) reads as such, never as an error
      if (x?.status === 422 && refusal(x).code === 'report_not_available') this.notSetUp.set(true);
      else this.error.set(x);
    }
  }
}

/**
 * Run 12 R3 (SAF-32-AC4; spec R3 section 6; F744): scr-saf-inspection-certificate (/safety/inspections/:id/certificate, pack_records.view).
 * The printable certificate of an inspection signed in its certification slot, as the server answers it (GET /pack-records/{id}/certificate; the backend audits each
 * opening records.inspection.certificate_printed): procedure and revision, equipment, inspection date, employees reviewed, performed by,
 * method, result, open deviations at certification and the certification signature (signer, meaning, level, hash). A QR code opens the
 * inspection record. Print hides the page chrome; one column at phone width.
 */
@Component({
  selector: 'ww-safety-inspection-certificate',
  imports: [RouterLink, StateBanner, EmptyState, ExactPipe, FriendlyPipe, WoQr],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0}
    .ic-head{display:flex;flex-wrap:wrap;gap:var(--ww-s3);justify-content:space-between;align-items:flex-start}
    .ic-actions{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}
    .ic-qr{display:flex;flex-direction:column;align-items:flex-start;gap:var(--ww-s1);max-width:180px}
    .ic-kv{display:grid;grid-template-columns:minmax(0,12rem) minmax(0,1fr);gap:var(--ww-s1) var(--ww-s3);margin:0}
    .ic-kv dt{font-weight:600}.ic-kv dd{margin:0;overflow-wrap:anywhere}
    @media (max-width:600px){.ic-kv{grid-template-columns:minmax(0,1fr)}.ic-kv dd{margin-bottom:var(--ww-s2)}}
    @media print{.ic-actions,.ww-crumbs{display:none}.ww-card{break-inside:avoid;box-shadow:none}}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/safety/inspections">{{ s.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    @if (notCertified()) {
      <ww-empty-state [title]="s.notCertified" [body]="s.notCertifiedBody" />
      <p><a class="ww-btn" [routerLink]="recordLink()">{{ s.back }}</a></p>
    } @else {
      <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
      @if (cert(); as x) {
        <div class="ic-head">
          <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ x.procedureIdentifier ?? c.dash }} - {{ revisionLine(x) }}</p></div>
          <div class="ic-qr"><ww-wo-qr [text]="qrTarget()" [number]="x.procedureIdentifier ?? id" /><span class="ww-hint">{{ s.qrHint }}</span></div>
        </div>
        <div class="ic-actions"><button type="button" class="ww-btn" (click)="printNow()">{{ s.printNow }}</button>
          <a class="ww-btn" [routerLink]="recordLink()">{{ s.back }}</a></div>
        <section class="ww-card" aria-labelledby="ic-insp"><h2 id="ic-insp">{{ s.date }}</h2>
          <dl class="ic-kv">
            <dt>{{ s.procedure }}</dt><dd>{{ x.procedureIdentifier ?? c.dash }}</dd>
            <dt>{{ s.revision }}</dt><dd>{{ x.revisionNo ?? c.dash }}</dd>
            <dt>{{ s.equipment }}</dt><dd>{{ x.equipment.length ? x.equipment.join(', ') : c.dash }}</dd>
            <dt>{{ s.date }}</dt><dd>{{ x.inspectionDate ?? c.dash }}</dd>
            <dt>{{ s.performedBy }}</dt><dd>{{ x.performedBy ?? c.dash }}</dd>
            <dt>{{ s.method }}</dt><dd>{{ choice(x.method) }}</dd>
            <dt>{{ s.result }}</dt><dd>{{ choice(x.result) }}</dd>
            <dt>{{ s.employees }}</dt><dd>{{ x.employees.length ? x.employees.join(', ') : c.dash }}@if (x.pendingCount) { <br /><span class="ww-muted">{{ pendingLine(x) }}</span> }</dd>
            <dt>{{ s.deviations }}</dt><dd>{{ x.openDeviationsAtCertification }}</dd>
          </dl>
        </section>
        <section class="ww-card" aria-labelledby="ic-sig"><h2 id="ic-sig">{{ s.signer }}</h2>
          <dl class="ic-kv">
            <dt>{{ s.signer }}</dt><dd>{{ x.signerName }}</dd>
            <dt>{{ s.meaning }}</dt><dd>{{ choice(x.meaning) }}</dd>
            <dt>{{ s.level }}</dt><dd>{{ x.level }}</dd>
            <dt>{{ s.signedAt }}</dt><dd><time [attr.datetime]="x.signedAt" [title]="x.signedAt | exact">{{ x.signedAt | friendly }}</time></dd>
            <dt>{{ s.hash }}</dt><dd><code>{{ x.hashAlg }}</code> <code>{{ x.hash }}</code></dd>
            <dt>{{ s.layout }}</dt><dd>{{ x.layoutVersion ?? c.dash }}</dd>
          </dl>
        </section>
        <p class="ww-hint">{{ s.note }}</p>
      } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
    }
  `,
})
export class InspectionCertificatePage implements OnInit {
  readonly s = saf.certificate;
  readonly c = saf.common;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly destroyRef = inject(DestroyRef);
  id = '';
  readonly cert = signal<InspectionCertificate | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly notCertified = signal(false);
  readonly qrTarget = signal('');
  recordLink = () => ['/records/pack', INSPECTION_TYPE, this.id];
  revisionLine = (x: InspectionCertificate) => (x.revisionNo !== null && x.revisionNo !== undefined ? fmt(this.c.rev, { n: x.revisionNo }) : this.c.dash);
  pendingLine = (x: InspectionCertificate) => fmt(this.s.pending, { n: x.pendingCount });
  choice = (v: string | null | undefined) => (v ? labelOf(v) : this.c.dash);

  ngOnInit(): void {
    const sub = this.route.paramMap.subscribe((p) => {
      this.id = p.get('id') ?? '';
      this.qrTarget.set(certificateTarget(globalThis.location?.origin ?? '', this.id));
      void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  async load(): Promise<void> {
    const id = this.id;
    this.cert.set(null); // Run 12 RF D (R3 delta Low): another id never shows the previous certificate while its own answer is pending
    this.error.set(null);
    this.notCertified.set(false);
    try {
      const x = await this.api.get<InspectionCertificate>(`/pack-records/${id}/certificate`);
      if (id !== this.id) return;
      this.cert.set({ ...x, equipment: x?.equipment ?? [], employees: x?.employees ?? [] });
    } catch (e) {
      if (id !== this.id) return;
      this.cert.set(null);
      if (refusal(e).code === 'record_not_certified') this.notCertified.set(true);
      else this.error.set(e as ApiError);
    }
  }

  printNow(): void {
    globalThis.print?.();
  }
}
