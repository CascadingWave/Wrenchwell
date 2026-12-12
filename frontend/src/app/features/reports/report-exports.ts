import { HttpClient } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, linkedSignal, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { ReportsAccess } from '../../core/reports-access';
import { Session } from '../../core/session';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { whenIn } from '../records/common';
import { countText, downloadCsv } from './reports-r3';
import { itemsOf } from './reports-r4';
import { rptR7 } from './reports-strings-r7';

/** Run 7 R3 (ONB-R7-8): ReportExportView, the queued export request (GET /reports/exports, /{id}; the 202 body of a catalog or saved export). */
export interface ReportExportView {
  id: string;
  state: 'queued' | 'running' | 'ready' | 'failed' | 'cancelled' | 'expired' | string;
  title: string;
  rowCount: number | null;
  requestedAt: string;
  finishedAt: string | null;
  expiresAt: string | null;
  failureCode: string | null;
  message: string | null;
  fileLink: string | null;
}

const s = rptR7.exports;
export const exportStateWord = (v: ReportExportView) => s.states[v.state] ?? v.state;
export const exportStateTone = (v: ReportExportView) =>
  v.state === 'ready' ? 'success' : v.state === 'failed' ? 'danger' : v.state === 'running' || v.state === 'queued' ? 'info' : 'neutral';
/** Review fix round 2 (38): the expiry in the organization's own zone (whenIn), never a fixed zone. */
const untilText = (v: ReportExportView, zone: string) => (v.expiresAt ? fmt(s.until, { date: whenIn(v.expiresAt, zone) }) : '');
/** Gate 4 item 41: the organization's zone as a signal, so the text follows the session. */
const orgZone = () => {
  const session = inject(Session);
  return computed(() => session.me()?.organization.defaultTimeZone ?? 'UTC');
};

/** The row actions of a queued export: Check status, Cancel export (queued), Download export (ready). */
class ExportActions {
  private readonly api = inject(Api);
  private readonly http = inject(HttpClient);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);

  async check(v: ReportExportView): Promise<ReportExportView | null> {
    return this.run(() => this.api.get<ReportExportView>(`/reports/exports/${encodeURIComponent(v.id)}`));
  }

  async cancel(v: ReportExportView): Promise<ReportExportView | null> {
    return this.run(() => this.api.post<ReportExportView>(`/reports/exports/${encodeURIComponent(v.id)}/cancel`, {}));
  }

  async download(v: ReportExportView): Promise<void> {
    await this.run(async () => {
      await downloadCsv(this.http, `/reports/exports/${encodeURIComponent(v.id)}/file`, {});
      return null;
    });
  }

  private async run<T>(work: () => Promise<T>): Promise<T | null> {
    if (this.busy()) return null;
    this.busy.set(true);
    this.failure.set(null);
    try {
      return await work();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.failure.set(x.problem?.detail || s.actionFailed);
      return null;
    } finally {
      this.busy.set(false);
    }
  }
}

/**
 * The "Export queued" status after a catalog or saved export answered 202 (no file saved): the row count, the state word, Check status,
 * Cancel export while queued, Download export with "Available until" when ready, the server's message when failed. A status, never an alert.
 */
@Component({
  selector: 'ww-rpt-export-status',
  imports: [],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rx-row{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:center;margin-top:var(--ww-s2)}`],
  template: `
    <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
      <div><h2>{{ s.queuedTitle }}</h2><p>{{ bodyText() }}</p>
        <div class="rx-row"><strong>{{ cur().title }}</strong><span [class]="'ww-status ww-status--' + tone(cur())">{{ word(cur()) }}</span>
          <button type="button" class="ww-btn ww-btn-sm" [disabled]="act.busy()" (click)="check()">{{ s.check }}</button>
          @if (cur().state === 'queued') { <button type="button" class="ww-btn ww-btn-sm" [disabled]="act.busy()" (click)="cancel()">{{ s.cancel }}</button> }
          @if (cur().state === 'ready') {
            <button type="button" class="ww-btn ww-btn-sm ww-btn--primary" [disabled]="act.busy()" (click)="act.download(cur())">{{ s.download }}</button>
            @if (until(cur()); as u) { <span class="ww-hint">{{ u }}</span> }
          }
        </div>
        @if (cur().state === 'failed') { <p>{{ cur().message || s.failedNoReason }}</p> }
        @if (act.failure(); as f) { <p class="ww-error">{{ f }}</p> }
      </div></div>
  `,
})
export class ExportStatus {
  readonly s = s;
  readonly view = input.required<ReportExportView>();
  readonly cur = linkedSignal(() => this.view());
  readonly act = new ExportActions();
  word = exportStateWord;
  tone = exportStateTone;
  private readonly zone = orgZone();
  until = (v: ReportExportView) => untilText(v, this.zone());
  bodyText = () => fmt(s.queuedBody, { rows: countText(this.cur().rowCount ?? 0) });

  async check(): Promise<void> {
    const v = await this.act.check(this.cur());
    if (v) this.cur.set(v);
  }

  async cancel(): Promise<void> {
    const v = await this.act.cancel(this.cur());
    if (v) this.cur.set(v);
  }
}

/** Report catalog "My exports" (GET /reports/exports), shown only when the access view allows CSV export; no request otherwise. */
@Component({
  selector: 'ww-rpt-my-exports',
  imports: [FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (allowed()) {
      <section aria-labelledby="rx-mine-h">
        <h2 id="rx-mine-h">{{ s.mine }}</h2>
        @if (act.failure(); as f) { <p class="ww-error">{{ f }}</p> }
        @if (loadFailed()) { <p>{{ s.loadFailed }}</p> }
        @else if (list(); as l) {
          @if (!l.length) { <p class="ww-muted">{{ s.none }}</p> }
          @else {
            <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.mine }}</caption>
              <thead><tr><th scope="col">{{ s.report }}</th><th scope="col">{{ s.rows }}</th><th scope="col">{{ s.requested }}</th><th scope="col">{{ s.state }}</th>
                <th scope="col"><span class="ww-sr">{{ s.actions }}</span></th></tr></thead>
              <tbody>@for (v of l; track v.id) {
                <tr><td>{{ v.title }}</td><td><span class="ww-num">{{ rows(v) }}</span></td>
                  <td><time [attr.datetime]="v.requestedAt" [title]="v.requestedAt | exact">{{ v.requestedAt | friendly }}</time></td>
                  <td><span [class]="'ww-status ww-status--' + tone(v)">{{ word(v) }}</span>@if (v.state === 'failed' && v.message) { <span class="ww-hint"> {{ v.message }}</span> }</td>
                  <td><div class="ww-rowact">
                    <button type="button" class="ww-btn ww-btn-sm" [disabled]="act.busy()" (click)="check(v)">{{ s.check }}</button>
                    @if (v.state === 'queued') { <button type="button" class="ww-btn ww-btn-sm" [disabled]="act.busy()" (click)="cancel(v)">{{ s.cancel }}</button> }
                    @if (v.state === 'ready') { <button type="button" class="ww-btn ww-btn-sm" [disabled]="act.busy()" (click)="act.download(v)">{{ s.download }}</button>
                      @if (until(v); as u) { <span class="ww-hint">{{ u }}</span> } }
                  </div></td></tr>
              }</tbody></table></div>
          }
        } @else { <p class="ww-loading" role="status">{{ s.loading }}</p> }
      </section>
    }
  `,
})
export class MyExports implements OnInit {
  readonly s = s;
  private readonly api = inject(Api);
  private readonly access = inject(ReportsAccess);
  readonly act = new ExportActions();
  readonly allowed = signal(false);
  readonly list = signal<ReportExportView[] | null>(null);
  readonly loadFailed = signal(false);
  word = exportStateWord;
  tone = exportStateTone;
  private readonly zone = orgZone();
  until = (v: ReportExportView) => untilText(v, this.zone());
  rows = (v: ReportExportView) => (v.rowCount === null ? '-' : countText(v.rowCount));

  async ngOnInit(): Promise<void> {
    const a = await this.access.load();
    if (!(a?.exportCsv ?? a?.export)) return;
    this.allowed.set(true);
    try {
      this.list.set(itemsOf<ReportExportView>(await this.api.get<unknown>('/reports/exports')));
    } catch {
      this.loadFailed.set(true);
    }
  }

  async check(v: ReportExportView): Promise<void> {
    const fresh = await this.act.check(v);
    if (fresh) this.replace(fresh);
  }

  async cancel(v: ReportExportView): Promise<void> {
    const fresh = await this.act.cancel(v);
    if (fresh) this.replace(fresh);
  }

  private replace(v: ReportExportView): void {
    this.list.set((this.list() ?? []).map((x) => (x.id === v.id ? v : x)));
  }
}
