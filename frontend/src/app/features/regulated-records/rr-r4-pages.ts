import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { rr4 } from '../../core/strings/regulated-records-r4';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { ExactPipe } from '../../shell/when';
import { codeOf, opId, refusalText } from './rr-models';
import {
  ExternalSigner, GateDocument, PendingPolicy, SIGNERS_REPORT, ackBody, confirmLine, externalSigners, normalizePending, revisionFileUrl, sha256Hex,
} from './rr-models-r4';

const P = rr4.policies;

/**
 * Run 15 R4 (REC-48, spec 4.2; D2): /regulated-records/policies, "My policies to acknowledge" (any signed-in person, own list). Each policy
 * revision in force (and an upcoming one, shown but not yet asked) with a link to its stored file; the person ticks "I have read revision n
 * of title." and acknowledges: the file is read and its SHA-256 sent with the revision (the server compares it with the stored file, so the
 * acknowledgment names the file as stored). A 404 (the pack is off for the caller's sites) shows the not-available state.
 */
@Component({
  selector: 'ww-rr-policies',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.pa-list{list-style:none;margin:0;padding:0;display:grid;gap:var(--ww-s3)}.pa-list>li{min-width:0;overflow-wrap:anywhere}
    .pa-check{display:flex;gap:var(--ww-s2);align-items:flex-start}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/account">{{ s.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="pa-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (unavailable()) {
      <div class="ww-empty" data-testid="pa-unavailable"><h2>{{ s.unavailable }}</h2></div>
    } @else if (error(); as e) {
      <ww-state [error]="e" [what]="s.what" (retry)="load()" />
    } @else if (items(); as list) {
      @if (!list.length) { <div class="ww-empty" data-testid="pa-none"><h2>{{ s.none }}</h2></div> }
      @else {
        <ul class="pa-list" [attr.aria-label]="s.title">
          @for (p of list; track key(p)) {
            <li class="ww-card" [attr.data-policy]="p.documentId" [attr.data-revision]="p.revisionNo">
              <h2 class="ww-h3">{{ p.title }}</h2>
              <p>{{ revision(p) }}
                <span [class]="'ww-chip ' + (p.state === 'upcoming' ? 'ww-chip--neutral' : 'ww-chip--info')">{{ p.state === 'upcoming' ? s.upcoming : s.inForce }}</span>
                @if (p.state === 'in_force') { <span [class]="'ww-chip ' + (p.blocking ? 'ww-chip--warning' : 'ww-chip--neutral')">{{ p.blocking ? s.blocking : s.notBlocking }}</span> }</p>
              @if (p.effectiveOn) { <p class="ww-hint">{{ (p.state === 'upcoming' ? s.upcomingOn : s.effectiveOn).replace('{date}', p.effectiveOn) }}</p> }
              <p><a [href]="fileUrl(p)" target="_blank" rel="noopener">{{ openText(p) }}</a></p>
              @if (p.state === 'upcoming') { <p class="ww-hint">{{ s.upcomingHint }}</p> }
              @else {
                <form class="ww-form" [attr.data-ww-form]="'policy-ack-' + key(p)" [attr.aria-label]="s.acknowledge" novalidate (submit)="$event.preventDefault(); acknowledge(p)">
                  <div class="ww-field" [class.is-invalid]="!!errs()[key(p)]">
                    <label class="pa-check" [attr.for]="'pa-c-' + key(p)">
                      <input type="checkbox" [id]="'pa-c-' + key(p)" [attr.name]="'pa-c-' + key(p)" [checked]="!!checked()[key(p)]"
                        [attr.aria-invalid]="errs()[key(p)] ? 'true' : null" [attr.aria-describedby]="errs()[key(p)] ? 'pa-e-' + key(p) : null"
                        (change)="tick(p, $any($event.target).checked)" />
                      <span>{{ line(p) }}</span></label>
                    @if (errs()[key(p)]) { <span class="ww-error" role="alert" [id]="'pa-e-' + key(p)">{{ errs()[key(p)] }}</span> }
                  </div>
                  @if (refused()[key(p)]; as m) { <div class="ww-banner ww-banner--error" role="alert" data-testid="pa-refused"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ m }}</p></div> }
                  <div class="ww-actions"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.acknowledge }}</button></div>
                </form>
              }
            </li>
          }
        </ul>
      }
    } @else { <div class="ww-loading" role="status">{{ s.loading }}</div> }
  `,
})
export class PolicyAcknowledgmentsPage implements OnInit {
  readonly s = P;
  private readonly api = inject(Api);
  private readonly http = inject(HttpClient);
  private readonly saved = inject(Saved);
  readonly items = signal<PendingPolicy[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly unavailable = signal(false);
  readonly checked = signal<Record<string, boolean>>({});
  readonly errs = signal<Record<string, string>>({});
  readonly refused = signal<Record<string, string>>({});
  readonly busy = signal(false);
  /** One operation id per policy revision until a definite answer (a lost answer retried records one row). */
  private ops: Record<string, string> = {};
  key = (p: PendingPolicy) => `${p.documentId}-${p.revisionNo}`;
  line = confirmLine;
  revision = (p: PendingPolicy) => fmt(P.revision, { n: p.revisionNo });
  openText = (p: PendingPolicy) => fmt(P.open, { n: p.revisionNo });
  fileUrl = (p: PendingPolicy) => revisionFileUrl(p.documentId, p.revisionNo);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.unavailable.set(false);
    try {
      this.items.set(normalizePending(await this.api.get<unknown>('/regulated-records/policy-acknowledgments/pending')));
    } catch (x) {
      this.items.set(null);
      if (!(x instanceof ApiError)) throw x;
      if (x.status === 404) this.unavailable.set(true);
      else this.error.set(x);
    }
  }

  tick(p: PendingPolicy, on: boolean): void {
    this.checked.update((m) => ({ ...m, [this.key(p)]: on }));
    if (on) this.errs.update((m) => ({ ...m, [this.key(p)]: '' }));
  }

  /** The SHA-256 of the stored file as this browser received it; the list's own hash where the file cannot be read or digested here. */
  private async fileHash(p: PendingPolicy): Promise<string | null> {
    try {
      const bytes = await firstValueFrom(this.http.get(this.fileUrl(p), { responseType: 'arraybuffer', headers: { 'X-Requested-With': 'XMLHttpRequest' } }));
      return (await sha256Hex(bytes)) ?? p.fileSha256;
    } catch {
      return p.fileSha256;
    }
  }

  async acknowledge(p: PendingPolicy): Promise<void> {
    if (this.busy()) return;
    const k = this.key(p);
    this.refused.update((m) => ({ ...m, [k]: '' }));
    if (!this.checked()[k]) {
      this.errs.update((m) => ({ ...m, [k]: P.confirmRequired }));
      setTimeout(() => document.getElementById('pa-c-' + k)?.focus());
      return;
    }
    this.busy.set(true);
    try {
      const hash = await this.fileHash(p);
      if (!hash) {
        this.refused.update((m) => ({ ...m, [k]: P.fileUnreadable }));
        return;
      }
      this.ops[k] ??= opId();
      await this.api.post('/regulated-records/policy-acknowledgments', ackBody(p, hash, true), { 'X-Client-Operation-Id': this.ops[k] });
      delete this.ops[k];
      this.saved.saved(fmt(P.acknowledged, { n: p.revisionNo, title: p.title }));
      await this.load();
    } catch (x) {
      if (x instanceof ApiError && x.status >= 400) delete this.ops[k];
      if (codeOf(x) === 'already_acknowledged') {
        await this.load();
        return;
      }
      this.refused.update((m) => ({ ...m, [k]: refusalText(x, P.failed) }));
      if (codeOf(x) === 'policy_ack_revision_not_current') await this.load();
    } finally {
      this.busy.set(false);
    }
  }
}

/**
 * Run 15 R4 (REC-48, D3): the documents named by a 409 policy_ack_required in a sign dialog, each a link to the person's acknowledgment
 * screen (and the document when the person may open it). Nothing is drawn for any other answer.
 */
@Component({
  selector: 'ww-rr-policy-gate',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (documents().length) {
      <section class="ww-card" aria-labelledby="pg-h" data-testid="policy-gate">
        <h3 id="pg-h">{{ s.title }}</h3>
        <ul>@for (d of documents(); track d.documentId) {
          <li [attr.data-policy]="d.documentId">@if (docs) { <a [routerLink]="['/documents', d.documentId]">{{ docLine(d) }}</a> } @else { {{ docLine(d) }} }</li>
        }</ul>
        <p><a routerLink="/regulated-records/policies">{{ s.openList }}</a></p>
      </section>
    }
  `,
})
export class RrPolicyGate {
  readonly s = rr4.gate;
  readonly documents = input<GateDocument[]>([]);
  readonly docs = inject(Session).can('documents.view');
  docLine = (d: GateDocument) => (d.revisionNo ? fmt(this.s.document, { title: d.title || d.documentId, n: d.revisionNo }) : d.title || d.documentId);
}

/**
 * Run 15 R4 (REC-52, PD14): the sign-only external signers of the signers report (rows with an external kind) on the access review screen.
 * Read only for audit.view holders; the section is left out when the report cannot be read.
 */
@Component({
  selector: 'ww-rr-external-signers',
  imports: [RouterLink, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (rows(); as list) {
      <section class="ww-card" aria-labelledby="ex-h" data-testid="external-signers">
        <h2 id="ex-h">{{ s.title }}</h2><p>{{ s.intro }}</p>
        @if (list.length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
            <thead><tr><th scope="col">{{ s.person }}</th><th scope="col">{{ s.kind }}</th><th scope="col">{{ s.sites }}</th><th scope="col">{{ s.expires }}</th></tr></thead>
            <tbody>@for (r of list; track $index) {
              <tr [attr.data-user]="r.userId"><td>@if (r.userId) { <a [routerLink]="['/admin/users', r.userId]">{{ r.person || r.userId }}</a> } @else { {{ r.person }} }</td>
                <td>{{ s.kinds[r.kind] ?? r.kind }}</td><td>{{ r.sites || '-' }}</td>
                <td>@if (r.expiresAt) { <time [attr.datetime]="r.expiresAt">{{ r.expiresAt | exact }}</time> } @else { - }</td></tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ s.none }}</p> }
      </section>
    }
  `,
})
export class RrExternalSigners implements OnInit {
  readonly s = rr4.external;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  readonly rows = signal<ExternalSigner[] | null>(null);

  ngOnInit(): void {
    if (this.session.can('audit.view') && this.session.can('reports.view')) void this.load();
  }

  async load(): Promise<void> {
    try {
      this.rows.set(externalSigners(await this.api.get<unknown>(`/reports/${SIGNERS_REPORT}/rows`, { pageSize: 500 })));
    } catch (x) {
      this.rows.set(null);
      if (!(x instanceof ApiError)) throw x;
    }
  }
}
