import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { StatusBadge } from '../../shell/table/status-badge';
import { whenIn } from '../records/common';
import { sentence } from '../identity/r4-models';

export interface DocumentRevisionState {
  id?: string;
  revisionNo: number;
  state: string;
  approvedByUserId: string | null;
  approvedByName: string | null;
  approvedAt: string | null;
  effectiveDate: string | null;
  supersededAt: string | null;
  fileObjectId?: string;
  fileName?: string;
  uploadedByName?: string;
  uploadedAt?: string;
  revisionNote?: string | null;
}

export interface DocumentLink {
  id: string;
  targetKind: string;
  targetId: string;
  targetLabel?: string | null;
  createdAt?: string;
  endedAt?: string | null;
}

export interface DocumentDetail {
  id: string;
  title: string;
  ownerKind: string;
  assetId?: string | null;
  status?: string;
  approvalRequired: boolean;
  currentRevisionNo: number | null;
  revisions: DocumentRevisionState[];
  links?: DocumentLink[];
  canApprove?: boolean;
  rowVersion: number;
}

const T = {
  crumb: 'Controlled documents', what: 'document', loading: 'Loading the document...', dash: '-',
  approval: 'Approval required', yes: 'Yes', no: 'No', current: 'Current revision', owner: 'Belongs to',
  revisions: 'Revisions', caption: 'Revisions of the document', rev: 'Revision', state: 'State', approver: 'Approver', approvedAt: 'Approved', effective: 'Effective',
  uploaded: 'Uploaded by', file: 'File', download: 'Download', notRecorded: 'approver not recorded', approve: 'Approve', approveName: 'Approve revision {n}',
  approved: 'Revision {n} approved; it is now the current revision.', failed: 'The revision was not approved. Try again.',
  approveHint: 'The person who uploaded a revision cannot approve it.', links: 'Linked to', noLinks: 'Not linked to any asset, location or asset class.',
  ended: 'ended', revisionN: 'Revision {n}',
  states: { draft: 'Draft', approved: 'Approved', superseded: 'Superseded' } as Record<string, string>,
  kinds: { asset: 'Asset', location_node: 'Location', asset_class: 'Asset class', register: 'Controlled register' } as Record<string, string>,
};

const tone = (s: string) => (s === 'approved' ? 'success' : s === 'draft' ? 'info' : 'neutral') as 'success' | 'info' | 'neutral';

/**
 * Run 9 R5 (PEN-35-AC3/AC8; D16): scr-doc-detail (/documents/:id, documents.view). One row per revision with its state, the approver (or
 * "approver not recorded" for a legacy revision approved before approvals existed) and a download; a draft offers "Approve" with
 * documents.approve (the server refuses the uploader by name and the sentence is shown). The open and ended links are listed.
 */
@Component({
  selector: 'ww-document-detail',
  imports: [RouterLink, StateBanner, StatusBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/documents/controlled">{{ t.crumb }}</a></li><li aria-current="page">{{ doc()?.title ?? t.what }}</li></ol></nav>
    <ww-state [error]="error()" [what]="t.what" (retry)="load()" />
    @if (doc(); as d) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ d.title }}</h1>
        <p class="ww-sub">{{ t.owner }}: {{ kind(d.ownerKind) }}. {{ t.approval }}: {{ d.approvalRequired ? t.yes : t.no }}. {{ t.current }}: {{ d.currentRevisionNo ?? t.dash }}.</p></div></div>
      @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
      @if (notice(); as n) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ n }}</p></div> }
      <section class="ww-card">
        <h2>{{ t.revisions }}</h2>
        @if (canApprove(d)) { <p class="ww-hint">{{ t.approveHint }}</p> }
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ t.caption }}</caption>
          <thead><tr><th scope="col">{{ t.rev }}</th><th scope="col">{{ t.state }}</th><th scope="col">{{ t.approver }}</th><th scope="col">{{ t.approvedAt }}</th>
            <th scope="col">{{ t.effective }}</th><th scope="col">{{ t.uploaded }}</th><th scope="col">{{ t.file }}</th></tr></thead>
          <tbody>@for (r of d.revisions; track r.revisionNo) {
            <tr><td>{{ revName(r.revisionNo) }}</td><td><ww-status-badge [label]="stateText(r.state)" [tone]="tone(r.state)" /></td>
              <td>{{ approverText(r) }}</td><td>{{ when(r.approvedAt) }}</td><td>{{ r.effectiveDate ?? t.dash }}</td><td>{{ r.uploadedByName ?? t.dash }}</td>
              <td><a class="ww-rec" [href]="fileUrl(d, r.revisionNo)" download>{{ t.download }}</a>
                @if (r.state === 'draft' && canApprove(d)) {
                  <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" [attr.aria-label]="approveName(r.revisionNo)" (click)="approve(d, r)">{{ t.approve }}</button>
                }</td></tr>
          }</tbody></table></div>
      </section>
      <section class="ww-card">
        <h2>{{ t.links }}</h2>
        @if (d.links?.length) {
          <ul>@for (l of d.links; track l.id) {
            <li>{{ kind(l.targetKind) }}: @if (l.targetKind === 'asset') { <a class="ww-rec" [routerLink]="['/assets', l.targetId]">{{ l.targetLabel ?? l.targetId }}</a> } @else { {{ l.targetLabel ?? l.targetId }} }
              @if (l.endedAt) { <span class="ww-hint">({{ t.ended }} {{ when(l.endedAt) }})</span> }</li>
          }</ul>
        } @else { <p class="ww-muted">{{ t.noLinks }}</p> }
      </section>
    } @else if (!error()) { <div class="ww-loading" role="status">{{ t.loading }}</div> }
  `,
})
export class DocumentDetailPage implements OnInit {
  readonly t = T;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly route = inject(ActivatedRoute);
  private readonly saved = inject(Saved);
  private readonly zone = this.session.me()?.organization?.defaultTimeZone ?? 'UTC';
  readonly doc = signal<DocumentDetail | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  readonly busy = signal(false);
  private id = '';

  tone = tone;
  stateText = (s: string) => T.states[s] ?? s;
  kind = (k: string) => T.kinds[k] ?? k;
  revName = (n: number) => T.revisionN.replace('{n}', String(n));
  approveName = (n: number) => T.approveName.replace('{n}', String(n));
  when = (v: string | null | undefined) => (v ? whenIn(v, this.zone) : T.dash);
  fileUrl = (d: DocumentDetail, n: number) => `/api/v1/documents/${d.id}/revisions/${n}/file`;
  canApprove = (d: DocumentDetail) => this.session.can('documents.approve') && d.canApprove !== false;
  approverText = (r: DocumentRevisionState) =>
    r.approvedByName ?? (r.state !== 'draft' && !r.approvedByUserId ? T.notRecorded : T.dash);

  ngOnInit(): void {
    this.route.paramMap.subscribe((p) => {
      this.id = p.get('id') ?? '';
      void this.load();
    });
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.doc.set(await this.api.get<DocumentDetail>(`/documents/${this.id}`));
    } catch (x) {
      this.error.set(x as ApiError);
    }
  }

  async approve(d: DocumentDetail, r: DocumentRevisionState): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    this.notice.set(null);
    try {
      await this.api.post(`/documents/${d.id}/revisions/${r.revisionNo}/approve`, {});
      const done = T.approved.replace('{n}', String(r.revisionNo));
      this.saved.saved(done);
      await this.load();
      this.notice.set(done);
    } catch (x) {
      this.failure.set(sentence(x, T.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
