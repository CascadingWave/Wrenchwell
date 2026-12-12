import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { DomSanitizer, SafeHtml } from '@angular/platform-browser';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { rr } from '../../core/strings/regulated-records';
import { ExactPipe } from '../../shell/when';
import { levelText } from './pack-models';
import { food } from '../../core/strings/food'; // Run 15 R8 (FDA-48)

/**
 * Run 13 R3 (FLT-38; spec 6): the printable page of a pack record (lazy 'records/pack/:id/print' and ':id/summary'): the page model of
 * GET /pack-records/{id}/print or /summary (server-audited before it is answered), the record's components, its follow-up dates, the
 * valid-through date, the entity block, the server-made QR of the signed-in record link and window.print(). An unsigned record is marked
 * "Not signed". The words say what was recorded and when it is valid through; they never make a claim about the vehicle.
 */
interface PrintComponent { key: string; label: string; result: string; date: string | null }

/** Run 15 R1 (REC-07, spec 4.11): one signature of the record as printed (the stored printed name and meaning label). */
export interface PrintSignature {
  slotNo: number | null; signerName: string; meaningLabel: string | null; meaning?: string | null; signedAt: string; level: string | null;
  recordVersion: number | null; versionCurrent?: boolean | null;
}

interface PrintPage {
  kind: string; recordId: string; recordTypeCode: string; title: string; inspectionDate: string | null; followUpDates: string[]; entityName: string | null;
  entityAddress: string | null; companyNumber: string | null; serialNumber: string | null; statement: string | null; validThrough: string | null; signed: boolean;
  qrSvg: string; note: string | null; components: PrintComponent[]; signerName: string | null; signedAt: string | null;
  /** Run 15 R1 (REC-07): every signature in slot order; absent from an older server (signerName and signedAt then stand for the newest one). */
  signatures?: PrintSignature[] | null;
  /**
   * Run 15 R8 (FDA-48, FDA-47-AC4): the identity block of a layout that asks for it: the facility (site name and address), the time of the work
   * and the time recorded as site-time text with the zone named, the performer's printed name as of signing and the initials (only while the
   * initials setting is on; derived at render, never stored). Absent or null otherwise.
   */
  facilityName?: string | null;
  facilityAddress?: string | null;
  occurredAtSite?: string | null;
  recordedAtSite?: string | null;
  performerNamePrinted?: string | null;
  performerInitials?: string | null;
}

/** Run 15 R8 (FDA-48): whether a print answer carries the identity block. */
export const hasIdentity = (p: PrintPage): boolean => !!(p.facilityName || p.performerNamePrinted || p.occurredAtSite || p.recordedAtSite);

/** The signatures of a print answer in slot order (a signature without a slot after the slotted ones, then by time). */
export function printSignatures(p: Pick<PrintPage, 'signatures'>): PrintSignature[] {
  const list = Array.isArray(p.signatures) ? [...p.signatures] : [];
  return list.sort((a, b) => (a.slotNo ?? Number.MAX_SAFE_INTEGER) - (b.slotNo ?? Number.MAX_SAFE_INTEGER) || (a.signedAt ?? '').localeCompare(b.signedAt ?? ''));
}

const ps = {
  report: 'Inspection report', summary: 'Inspection summary', print: 'Print', back: 'Back to the record', notSigned: 'Not signed', inspected: 'Inspection date',
  followUps: 'Follow-up dates', validThrough: 'Valid through', entity: 'Inspected by or kept by', address: 'Address', company: 'Company number', serial: 'Serial number',
  component: 'Component', result: 'Result', date: 'Date', signedBy: 'Signed by', loading: 'Loading the page', refused: 'This page cannot be printed', none: '-',
} as const;

@Component({
  selector: 'ww-pack-record-print',
  imports: [RouterLink, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <main class="ww-page ww-print" aria-labelledby="prt-h">
      @if (error(); as e) {
        <div class="ww-banner ww-banner--error" role="alert"><div><h1 id="prt-h">{{ s.refused }}</h1><p>{{ e }}</p></div></div>
      } @else if (page(); as p) {
        <div class="ww-pagehead">
          <div><h1 id="prt-h">{{ p.kind === 'summary' ? s.summary : s.report }}</h1><p class="ww-sub">{{ p.title }}</p></div>
          <div class="pk-actions">
            <button type="button" class="ww-btn ww-btn--primary" (click)="print()">{{ s.print }}</button>
            <a class="ww-btn" [routerLink]="['/records/pack', p.recordTypeCode, p.recordId]">{{ s.back }}</a>
          </div>
        </div>
        @if (!p.signed) { <p role="status"><span class="ww-chip ww-chip--warning">{{ s.notSigned }}</span></p> }
        @if (identity(p)) {
          <!-- Run 15 R8 (FDA-48): the facility and performer; the initials beside the name, never replacing it -->
          <section class="ww-card" aria-labelledby="prt-id-h" data-testid="print-identity">
            <h2 id="prt-id-h">{{ id.title }}</h2>
            <dl class="ww-kv">
              @if (p.facilityName) { <dt>{{ id.facility }}</dt><dd>{{ p.facilityName }}</dd> }
              @if (p.facilityAddress) { <dt>{{ id.address }}</dt><dd>{{ p.facilityAddress }}</dd> }
              @if (p.occurredAtSite) { <dt>{{ id.occurred }}</dt><dd>{{ p.occurredAtSite }}</dd> }
              @if (p.recordedAtSite) { <dt>{{ id.recorded }}</dt><dd>{{ p.recordedAtSite }}</dd> }
              @if (p.performerNamePrinted) { <dt>{{ id.performer }}</dt><dd>{{ p.performerNamePrinted }}</dd> }
              @if (p.performerNamePrinted && p.performerInitials) { <dt>{{ id.initials }}</dt><dd>{{ p.performerInitials }}</dd> }
            </dl>
          </section>
        }
        <section class="ww-card">
          <dl class="ww-kv">
            <dt>{{ s.inspected }}</dt><dd>{{ p.inspectionDate ?? s.none }}</dd>
            @if (p.followUpDates.length) { <dt>{{ s.followUps }}</dt><dd>{{ p.followUpDates.join(', ') }}</dd> }
            <dt>{{ s.entity }}</dt><dd>{{ p.entityName ?? s.none }}</dd>
            @if (p.entityAddress) { <dt>{{ s.address }}</dt><dd>{{ p.entityAddress }}</dd> }
            <dt>{{ s.company }}</dt><dd>{{ p.companyNumber ?? s.none }}</dd>
            <dt>{{ s.serial }}</dt><dd>{{ p.serialNumber ?? s.none }}</dd>
            @if (p.validThrough) { <dt>{{ s.validThrough }}</dt><dd>{{ p.validThrough }}</dd> }
            @if (p.signerName && !sigs().length) { <dt>{{ s.signedBy }}</dt><dd>{{ p.signerName }}</dd> }
          </dl>
          @if (p.statement) { <p>{{ p.statement }}</p> }
          @if (p.components.length) {
            <table class="ww-table"><thead><tr><th scope="col">{{ s.component }}</th><th scope="col">{{ s.result }}</th><th scope="col">{{ s.date }}</th></tr></thead>
              <tbody>@for (c of p.components; track c.key) { <tr><td>{{ c.label }}</td><td>{{ c.result }}</td><td>{{ c.date ?? s.none }}</td></tr> }</tbody></table>
          }
          @if (sigs().length) {
            <!-- Run 15 R1 (REC-07): one block per signature (printed name, meaning label, time, level, record version) -->
            <h2>{{ r.signatures }}</h2>
            @for (g of sigs(); track $index) {
              <section class="ww-card" data-testid="print-signature" [attr.aria-label]="g.slotNo != null ? slotN(g.slotNo) : r.signatures">
                <dl class="ww-kv">
                  @if (g.slotNo != null) { <dt>{{ r.slotLabel }}</dt><dd>{{ g.slotNo }}</dd> }
                  <dt>{{ r.signedBy }}</dt><dd>{{ g.signerName }}</dd>
                  <dt>{{ r.meaning }}</dt><dd>{{ g.meaningLabel ?? g.meaning ?? s.none }}</dd>
                  <dt>{{ r.signedAt }}</dt><dd><time [attr.datetime]="g.signedAt">{{ g.signedAt | exact }}</time></dd>
                  <dt>{{ r.level }}</dt><dd>{{ level(g.level) }}</dd>
                  <dt>{{ r.version }}</dt><dd>{{ versionLine(g) }}</dd>
                </dl>
              </section>
            }
          }
          @if (p.note) { <p class="ww-sub">{{ p.note }}</p> }
          <div class="ww-print-qr" [innerHTML]="qr()"></div>
        </section>
      } @else {
        <p role="status">{{ s.loading }}</p>
      }
    </main>
  `,
})
export class PackRecordPrintPage implements OnInit {
  readonly s = ps;
  readonly r = rr.print;
  readonly id = food.r8.identity;
  identity = hasIdentity;
  /** Run 15 R1 (REC-07): the signatures of the page in slot order (empty for an older answer). */
  readonly sigs = computed(() => {
    const p = this.page();
    return p ? printSignatures(p) : [];
  });
  level = levelText;
  slotN = (n: number) => fmt(rr.print.slot, { n });
  versionLine = (g: PrintSignature) => (g.recordVersion == null ? ps.none : g.versionCurrent === false ? fmt(rr.print.notCurrent, { version: g.recordVersion }) : String(g.recordVersion));
  readonly page = signal<PrintPage | null>(null);
  readonly error = signal<string | null>(null);
  readonly qr = signal<SafeHtml | null>(null);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly sanitizer = inject(DomSanitizer);

  ngOnInit(): void {
    const id = this.route.snapshot.paramMap.get('id') ?? '';
    const mode = this.route.snapshot.data['mode'] === 'summary' ? 'summary' : 'print';
    void this.api.get<PrintPage>(`/pack-records/${id}/${mode}`).then(
      (p) => {
        this.page.set(p);
        // the QR is the server's own SVG of the signed-in record link (never user text)
        this.qr.set(this.sanitizer.bypassSecurityTrustHtml(p.qrSvg));
      },
      (e: unknown) => this.error.set(e instanceof ApiError ? e.message : ps.refused),
    );
  }

  print(): void {
    window.print();
  }
}
