import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { s6 } from '../../core/strings/safety-r6';
import { saf } from '../../core/strings/safety';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { StatusBadge } from '../../shell/table/status-badge';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { AssetPicker, PickedAsset } from '../assets/picker';
import { WoDialog } from '../work-orders/dialog';
import { PackRecord, PackType, itemsOf, keepsOperation, layoutFields, levelOf, sendsAllFields, messageOf, operationId, refusal } from '../pack-records/pack-models';
import { PackFields, changedFields, fieldErrors, formValue, wireFields } from '../pack-records/pack-pages';
import { PackEntriesPanel, PackEntry } from '../pack-records/pack-panels';
import { PackNoticeComponent } from './pack-notice';
import { SafetyNav } from './safety-nav';
import { NOTICE_CODE, PROCEDURE_KIND, Person, ProcedureLink, ProcedureRevision, ProcedureView, mapFieldErrors, missingFields, newestRevision, readPeople } from './safety-models';

type Dialog = 'approve' | 'revision' | 'link' | null;
const HEADER_FORM = 'procedure-header';
const APPROVE_FORM = 'procedure-approve';
const REVISION_FORM = 'procedure-revision';
const LINK_FORM = 'procedure-link';
const WAIVER_MIN = 10;
const WAIVER_MAX = 500;
const NOTE_MIN = 3;
const NOTE_MAX = 500;
const LOCATION_MAX = 200;
const APPROVE_FIELDS: Record<string, string> = {
  password: 'password', credential: 'password', secondFactorCode: 'code', secondFactor: 'code', meaning: 'meaning', reason: 'waiver', 'noRetraining.reason': 'waiver',
};

/**
 * Run 12 R1e (SAF-16, SAF-17, SAF-19, SAF-21; spec R1 section 6): scr-saf-procedure (/safety/procedures/:id, documents.view). The notice;
 * the header and sections of the newest revision drawn from its layout (pack_records.edit while the revision is a draft; an approved
 * revision is locked); its energy sources and isolation points (add, withdraw); the revisions (Approve with the signing ceremony:
 * meaning, password, the authenticator code at the Part 11 style level and the optional "no retraining needed" reason, documents.approve;
 * New revision with a reason for change and minor edit, documents.edit); the covered assets (link type and location, documents.edit).
 * Failed writes keep the person's entries; each refused field shows under its own input.
 */
@Component({
  selector: 'ww-safety-procedure',
  imports: [RouterLink, StateBanner, StatusBadge, FriendlyPipe, ExactPipe, WoDialog, PackFields, PackEntriesPanel, PackNoticeComponent, SafetyNav, AssetPicker],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.sp-actions{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-start}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/safety/procedures">{{ p.procedures }}</a></li>
      <li aria-current="page">{{ view()?.identifier ?? '' }}</li></ol></nav>
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') { <div class="ww-empty"><h1>{{ d.notFound }}</h1><p>{{ d.notFoundBody }}</p><a class="ww-btn" routerLink="/safety/procedures">{{ p.procedures }}</a></div> }
      @else { <ww-state [error]="e" [what]="d.what" (retry)="load()" /> }
    } @else if (view(); as v) {
      <div class="ww-pagehead">
        <div><h1 id="page-h" tabindex="-1">{{ v.identifier }}: {{ v.title }}</h1><p class="ww-sub">{{ statusLine(v) }}</p></div>
        <div class="sp-actions">
          @if (newest(); as n) { <a class="ww-btn" [routerLink]="['/safety/procedures', v.id, 'print']" [queryParams]="{ rev: n.revisionNo }">{{ d.print }}</a> }
          <!-- Run 12 R6 (SAF-69, F531): the procedure's audit packet (records.export at its site and reports.export; the server decides the site) -->
          @if (canPacket) { <a class="ww-btn" routerLink="/reports/packets" [queryParams]="{ record: 'procedure:' + v.id, label: v.identifier }">{{ packetLabel }}</a> }
          @if (canRevise()) { <button type="button" class="ww-btn" (click)="open('revision')">{{ d.newRevision }}</button> }
          @if (approvable(); as n) { <button type="button" class="ww-btn ww-btn--primary" [attr.aria-label]="approveName(n.revisionNo)" (click)="openApprove(n)">{{ d.approve }}</button> }
        </div>
      </div>
      <ww-safety-nav />
      <ww-pack-notice [noticeCode]="notice" [siteId]="v.siteId" />
      @if (done(); as m) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ m }}</p></div> }

      <section class="ww-card" aria-labelledby="sp-h-h"><h2 id="sp-h-h">{{ headerTitle() }}</h2>
        @if (headerLocked()) { <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><p>{{ d.headerLocked }}</p></div> }
        @else if (!canEdit) { <p class="ww-hint">{{ d.headerReadOnly }}</p> }
        @if (saveError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ d.saveFailed }}</h2><p>{{ f }}</p>
          @if (conflict()) { <p><button type="button" class="ww-btn ww-btn-sm" (click)="load()">{{ c.reload }}</button></p> }</div></div> }
        <form [attr.data-ww-form]="headerForm" class="ww-form" (submit)="$event.preventDefault(); save()" novalidate>
          <ww-pack-fields [fields]="fields()" [values]="values()" [errors]="err()" prefix="sp-" [readonly]="!headerEditable()" [people]="people()" (changed)="setValue($event)" />
          @if (headerEditable()) { <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? c.saving : d.save }}</button></div> }
        </form>
      </section>

      @if (headerId(); as h) { <ww-pack-entries [recordId]="h" [layout]="header()?.layout" [initial]="entries()" [editable]="headerEditable()" (changed)="done.set(null)" /> }

      <section class="ww-card" aria-labelledby="sp-r-h"><h2 id="sp-r-h">{{ d.revisions }}</h2>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ d.revisionsCaption }}</caption>
          <thead><tr><th scope="col">{{ c.revision }}</th><th scope="col">{{ d.state }}</th><th scope="col">{{ d.effective }}</th><th scope="col">{{ d.approvedBy }}</th>
            <th scope="col">{{ d.note }}</th><th scope="col">{{ d.minor }}</th><th scope="col"><span class="ww-sr">{{ d.print }}</span></th></tr></thead>
          <tbody>@for (r of revisions(); track r.id) {
            <tr><td>{{ r.revisionNo }}</td><td><ww-status-badge [label]="stateLabel(r.state)" [tone]="r.state === 'approved' ? 'success' : r.state === 'draft' ? 'info' : 'neutral'" /></td>
              <td>{{ r.effectiveDate ?? c.dash }}</td><td>{{ r.approvedByName ?? c.dash }}</td><td>{{ r.revisionNote ?? c.dash }}</td><td>{{ r.minorEdit ? c.yes : c.no }}</td>
              <td><a class="ww-rec" [routerLink]="['/safety/procedures', v.id, 'print']" [queryParams]="{ rev: r.revisionNo }">{{ d.print }}</a></td></tr>
          }</tbody></table></div>
      </section>

      <section class="ww-card" aria-labelledby="sp-l-h"><h2 id="sp-l-h">{{ d.links }}</h2>
        @if (linkError(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
        @if (v.links.length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ d.linksCaption }}</caption>
            <thead><tr><th scope="col">{{ d.target }}</th><th scope="col">{{ d.linkType }}</th><th scope="col">{{ d.location }}</th><th scope="col">{{ d.since }}</th><th scope="col">{{ d.ended }}</th>
              @if (canLink) { <th scope="col"><span class="ww-sr">{{ d.endLink }}</span></th> }</tr></thead>
            <tbody>@for (l of v.links; track l.id) {
              <tr><td>@if (l.targetKind === 'asset') { <a class="ww-rec" [routerLink]="['/assets', l.targetId]">{{ l.targetLabel ?? l.targetId }}</a> } @else { {{ l.targetLabel ?? l.targetId }} }</td>
                <td>{{ linkTypeLabel(l.linkType) }}</td><td>{{ l.locationText ?? c.dash }}</td>
                <td><time [attr.datetime]="l.createdAt" [title]="l.createdAt | exact">{{ l.createdAt | friendly }}</time></td>
                <td>@if (l.endedAt) { <time [attr.datetime]="l.endedAt" [title]="l.endedAt | exact">{{ l.endedAt | friendly }}</time> } @else { {{ c.dash }} }</td>
                @if (canLink) { <td>@if (!l.endedAt) { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" [attr.aria-label]="endLinkName(l)" (click)="endLink(v, l)">{{ d.endLink }}</button> }</td> }</tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ d.linksNone }}</p> }
        @if (canLink) { <div class="ww-actions"><button type="button" class="ww-btn" (click)="open('link')">{{ d.addLink }}</button></div> }
      </section>

      @switch (dialog()) {
        @case ('approve') {
          @if (approving(); as n) {
            <ww-wo-dialog [heading]="approveTitle(n.revisionNo)" [intro]="a.intro" (dismissed)="close(approveForm)">
              <form [attr.data-ww-form]="approveForm" class="ww-form" (submit)="$event.preventDefault(); approve(v, n)" novalidate>
                @if (dialogError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ a.failed }}</h2><p>{{ f }}</p></div></div> }
                <div class="ww-field" [class.is-invalid]="dErr()['meaning']"><label for="sa-meaning">{{ a.meaning }} <span class="ww-req">{{ c.opt }}</span></label>
                  <input class="ww-input" id="sa-meaning" name="meaning" maxlength="200" aria-describedby="sa-meaning-h" [value]="meaning()" [attr.aria-invalid]="dErr()['meaning'] ? 'true' : null" (input)="meaning.set($any($event.target).value)" />
                  <span class="ww-hint" id="sa-meaning-h">{{ a.meaningHint }}</span>@if (dErr()['meaning']) { <span class="ww-error">{{ dErr()['meaning'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="dErr()['password']"><label for="sa-password">{{ a.password }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" id="sa-password" name="password" type="password" autocomplete="current-password" [value]="password()" [attr.aria-invalid]="dErr()['password'] ? 'true' : null"
                    [attr.aria-describedby]="dErr()['password'] ? 'sa-password-e' : null" (input)="password.set($any($event.target).value)" />
                  @if (dErr()['password']) { <span class="ww-error" id="sa-password-e">{{ dErr()['password'] }}</span> }</div>
                @if (part11()) {
                  <div class="ww-field" [class.is-invalid]="dErr()['code']"><label for="sa-code">{{ a.code }} <span class="ww-req">{{ c.req }}</span></label>
                    <input class="ww-input" id="sa-code" name="secondFactorCode" inputmode="numeric" autocomplete="one-time-code" maxlength="6" [value]="code()" [attr.aria-invalid]="dErr()['code'] ? 'true' : null" (input)="code.set($any($event.target).value)" />
                    @if (dErr()['code']) { <span class="ww-error">{{ dErr()['code'] }}</span> }</div>
                }
                <div class="ww-check"><input type="checkbox" id="sa-waive" name="noRetraining" [checked]="waive()" (change)="waive.set($any($event.target).checked)" /><label for="sa-waive">{{ a.noRetraining }}</label></div>
                <p class="ww-hint">{{ a.noRetrainingHint }}</p>
                @if (waive()) {
                  <div class="ww-field" [class.is-invalid]="dErr()['waiver']"><label for="sa-waiver">{{ a.noRetrainingReason }} <span class="ww-req">{{ c.req }}</span></label>
                    <textarea class="ww-textarea" id="sa-waiver" name="noRetrainingReason" rows="3" maxlength="500" [value]="waiver()" [attr.aria-invalid]="dErr()['waiver'] ? 'true' : null"
                      [attr.aria-describedby]="dErr()['waiver'] ? 'sa-waiver-e' : null" (input)="waiver.set($any($event.target).value)"></textarea>
                    @if (dErr()['waiver']) { <span class="ww-error" id="sa-waiver-e">{{ dErr()['waiver'] }}</span> }</div>
                }
                <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="close(approveForm)">{{ c.cancel }}</button>
                  <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ a.submit }}</button></div>
              </form>
            </ww-wo-dialog>
          }
        }
        @case ('revision') {
          <ww-wo-dialog [heading]="r.title" [intro]="r.intro" (dismissed)="close(revisionForm)">
            <form [attr.data-ww-form]="revisionForm" class="ww-form" (submit)="$event.preventDefault(); newRevision(v)" novalidate>
              @if (dialogError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ r.failed }}</h2><p>{{ f }}</p></div></div> }
              <div class="ww-field" [class.is-invalid]="dErr()['note']"><label for="sr-note">{{ r.note }} <span class="ww-req">{{ c.req }}</span></label>
                <textarea class="ww-textarea" id="sr-note" name="revisionNote" rows="3" maxlength="500" [value]="note()" [attr.aria-invalid]="dErr()['note'] ? 'true' : null"
                  [attr.aria-describedby]="dErr()['note'] ? 'sr-note-e' : null" (input)="note.set($any($event.target).value)"></textarea>
                @if (dErr()['note']) { <span class="ww-error" id="sr-note-e">{{ dErr()['note'] }}</span> }</div>
              <div class="ww-check"><input type="checkbox" id="sr-minor" name="minorEdit" [checked]="minor()" (change)="minor.set($any($event.target).checked)" /><label for="sr-minor">{{ r.minor }}</label></div>
              <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="close(revisionForm)">{{ c.cancel }}</button>
                <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ r.create }}</button></div>
            </form>
          </ww-wo-dialog>
        }
        @case ('link') {
          <ww-wo-dialog [heading]="d.addLink" (dismissed)="close(linkForm)">
            <form [attr.data-ww-form]="linkForm" class="ww-form" (submit)="$event.preventDefault(); addLink(v)" novalidate>
              @if (dialogError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
              <ww-asset-picker idPrefix="sl-asset" [label]="d.target" [required]="true" [selected]="asset()" [error]="dErr()['asset']" (picked)="asset.set($event)" />
              <div class="ww-field" [class.is-invalid]="dErr()['linkType']"><label for="sl-type">{{ d.linkType }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="sl-type" name="linkType" [attr.aria-invalid]="dErr()['linkType'] ? 'true' : null" [attr.aria-describedby]="dErr()['linkType'] ? 'sl-type-e' : null" (change)="linkType.set($any($event.target).value)">
                  <option value="" [selected]="!linkType()">{{ c.choose }}</option>
                  @for (t of linkTypes; track t) { <option [value]="t" [selected]="linkType() === t">{{ linkTypeLabel(t) }}</option> }
                </select>@if (dErr()['linkType']) { <span class="ww-error" id="sl-type-e">{{ dErr()['linkType'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="dErr()['location']"><label for="sl-loc">{{ d.location }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="sl-loc" name="locationText" [attr.maxlength]="locationMax" [value]="location()" [attr.aria-invalid]="dErr()['location'] ? 'true' : null" (input)="location.set($any($event.target).value)" />
                @if (dErr()['location']) { <span class="ww-error">{{ dErr()['location'] }}</span> }</div>
              <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="close(linkForm)">{{ c.cancel }}</button>
                <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ d.addLink }}</button></div>
            </form>
          </ww-wo-dialog>
        }
      }
    } @else { <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class ProcedureDetailPage implements OnInit {
  readonly p = saf.pages;
  readonly d = saf.detail;
  readonly a = saf.approve;
  readonly r = saf.newRevision;
  readonly c = saf.common;
  readonly notice = NOTICE_CODE;
  readonly headerForm = HEADER_FORM;
  readonly approveForm = APPROVE_FORM;
  readonly revisionForm = REVISION_FORM;
  readonly linkForm = LINK_FORM;
  readonly linkTypes = ['common', 'specific'];
  readonly locationMax = LOCATION_MAX;
  readonly session = inject(Session);
  readonly canPacket = this.session.can('records.export') && this.session.can('reports.export');
  readonly packetLabel = s6.packet.request;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly destroyRef = inject(DestroyRef);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  readonly canEdit = this.session.can('pack_records.edit');
  readonly canApprove = this.session.can('documents.approve');
  readonly canEditDoc = this.session.can('documents.edit');
  readonly canLink = this.canEditDoc;
  private id = '';
  readonly view = signal<ProcedureView | null>(null);
  readonly header = signal<PackRecord | null>(null);
  readonly type = signal<PackType | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly people = signal<Person[]>([]);
  readonly values = signal<Record<string, string | boolean>>({});
  readonly err = signal<Record<string, string>>({});
  readonly saveError = signal<string | null>(null);
  readonly conflict = signal(false);
  readonly done = signal<string | null>(null);
  readonly linkError = signal<string | null>(null);
  readonly busy = signal(false);
  readonly dialog = signal<Dialog>(null);
  readonly approving = signal<ProcedureRevision | null>(null);
  readonly dialogError = signal<string | null>(null);
  readonly dErr = signal<Record<string, string>>({});
  readonly meaning = signal('');
  readonly password = signal('');
  readonly code = signal('');
  readonly waive = signal(false);
  readonly waiver = signal('');
  readonly note = signal('');
  readonly minor = signal(false);
  readonly asset = signal<PickedAsset | null>(null);
  readonly linkType = signal('');
  readonly location = signal('');
  private op = operationId();

  readonly revisions = computed(() => [...(this.view()?.revisions ?? [])].sort((x, y) => y.revisionNo - x.revisionNo));
  readonly newest = computed(() => newestRevision(this.view()));
  readonly headerId = computed(() => this.newest()?.headerRecordId ?? null);
  readonly headerLocked = computed(() => !!this.header()?.lockedAt || !!this.header()?.closedAt || (this.newest()?.state ?? 'draft') !== 'draft');
  readonly headerEditable = computed(() => this.canEdit && !this.headerLocked() && !!this.header());
  /** Run 12 R1f (F629, F630): the header record's own layout (the API's), else the type's layout in force, else the header's values. */
  readonly fields = computed(() => layoutFields(this.header()?.layout ?? this.type()?.layout, this.type(), this.header()?.fields ?? this.view()?.header));
  readonly entries = computed<PackEntry[] | null>(() => (this.view()?.entries ?? null) as PackEntry[] | null);
  readonly part11 = computed(() => levelOf(this.type()) === 'part11');
  /** The draft that may be approved (documents.approve): the newest revision while it is a draft. */
  readonly approvable = computed(() => (this.canApprove && this.newest()?.state === 'draft' ? this.newest() : null));
  /** A new revision starts from an approved one; one draft at a time (the server refuses the rest, F618). */
  readonly canRevise = computed(() => this.canEditDoc && this.revisions().some((x) => x.state === 'approved') && !this.revisions().some((x) => x.state === 'draft'));
  readonly headerTitle = computed(() => fmt(this.d.headerTitle, { n: this.newest()?.revisionNo ?? '' }));
  stateLabel = (st: string) => saf.list.statuses[st] ?? st;
  linkTypeLabel = (t: string | null) => (t ? (this.d.linkTypes[t] ?? t) : this.c.dash);
  approveName = (n: number) => fmt(this.d.approveName, { n });
  approveTitle = (n: number) => fmt(this.a.title, { n });
  endLinkName = (l: ProcedureLink) => fmt(this.d.endLinkName, { name: l.targetLabel ?? l.targetId });
  statusLine = (v: ProcedureView) =>
    `${this.stateLabel(v.status)}${v.currentRevisionNo ? ' - ' + fmt(this.c.rev, { n: v.currentRevisionNo }) : ''}`;

  ngOnInit(): void {
    const sub = this.route.paramMap.subscribe((pm) => {
      this.id = pm.get('id') ?? '';
      this.view.set(null);
      this.header.set(null);
      void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
    void readPeople(this.api).then((list) => this.people.set(list));
  }

  async load(): Promise<void> {
    const id = this.id;
    this.loadError.set(null);
    this.saveError.set(null);
    this.conflict.set(false);
    try {
      const [v, types] = await Promise.all([this.api.get<ProcedureView>(`/procedures/${id}`), this.api.get<unknown>('/pack-records/types').catch(() => [])]);
      if (id !== this.id) return;
      this.type.set(itemsOf<PackType>(types).find((t) => t.code === (v.kind || PROCEDURE_KIND)) ?? null);
      this.view.set(v);
      const h = newestRevision(v)?.headerRecordId;
      const rec = h ? await this.api.get<PackRecord>(`/pack-records/${h}`).catch(() => null) : null;
      if (id !== this.id) return;
      this.showHeader(rec, v);
    } catch (e) {
      if (id === this.id) this.loadError.set(e as ApiError);
    }
  }

  private showHeader(rec: PackRecord | null, v: ProcedureView): void {
    this.header.set(rec);
    const source = rec?.fields ?? v.header ?? {};
    const vals: Record<string, string | boolean> = {};
    for (const f of this.fields()) vals[f.code] = formValue(f, source[f.code]);
    this.values.set(vals);
    this.err.set({});
  }

  setValue(e: { code: string; value: string | boolean }): void {
    this.values.set({ ...this.values(), [e.code]: e.value });
  }

  async save(): Promise<void> {
    const h = this.header();
    if (!h || this.busy()) return;
    const e = fieldErrors(this.fields(), this.values());
    this.err.set(e);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    this.saveError.set(null);
    this.conflict.set(false);
    this.done.set(null);
    try {
      const own = sendsAllFields(h.layout ?? this.type()?.layout, this.type());
      const fields = own ? wireFields(this.fields(), this.values()) : changedFields(this.fields(), h.fields, this.values());
      const next = await this.api.patch<PackRecord>(`/pack-records/${h.id}`, { fields, rowVersion: h.rowVersion });
      this.dirty.clear(HEADER_FORM);
      this.saved.saved(this.d.saved);
      this.done.set(this.d.saved);
      const v = this.view();
      if (next && typeof next === 'object' && 'fields' in next && v) this.showHeader(next, v);
      else await this.load();
    } catch (x) {
      const ex = x as ApiError;
      // the person's values stay in the form: a concurrent save or a locked header is explained, never silently overwritten
      const code = refusal(x).code;
      this.conflict.set(ex.status === 409 && code !== 'record_locked' && code !== 'record_sealed');
      if (ex.kind === 'validation') {
        const fe: Record<string, string> = {};
        for (const [k, msg] of Object.entries(ex.fieldErrors())) fe[k.startsWith('fields.') ? k.slice(7) : k] = msg;
        if (Object.keys(fe).length) this.err.set(fe);
      }
      this.saveError.set(keepsOperation(x) ? this.c.notSaved : messageOf(x, ex.status === 409 ? this.d.conflict : this.d.saveFailed));
    } finally {
      this.busy.set(false);
    }
  }

  open(what: Dialog): void {
    this.dialogError.set(null);
    this.dErr.set({});
    this.note.set('');
    this.minor.set(false);
    this.asset.set(null);
    this.linkType.set('');
    this.location.set('');
    this.op = operationId();
    this.dialog.set(what);
  }

  openApprove(n: ProcedureRevision): void {
    this.open('approve');
    this.meaning.set('');
    this.password.set('');
    this.code.set('');
    this.waive.set(false);
    this.waiver.set('');
    this.approving.set(n);
  }

  close(key: string): void {
    this.dirty.clear(key);
    this.password.set('');
    this.code.set('');
    this.dialog.set(null);
  }

  async approve(v: ProcedureView, n: ProcedureRevision): Promise<void> {
    const e: Record<string, string> = {};
    const waiver = this.waiver().trim();
    if (!this.password()) e['password'] = this.a.passwordRequired;
    if (this.part11() && !/^\d{6}$/.test(this.code().trim())) e['code'] = this.a.codeRequired;
    if (this.meaning().trim().length > 200) e['meaning'] = this.a.meaningMax;
    if (this.waive() && (waiver.length < WAIVER_MIN || waiver.length > WAIVER_MAX)) e['waiver'] = fmt(this.c.reasonLength, { min: WAIVER_MIN, max: WAIVER_MAX });
    this.dErr.set(e);
    if (Object.keys(e).length) return;
    await this.dialogWrite(APPROVE_FORM, async () => {
      await this.api.post(`/documents/${v.id}/revisions/${n.revisionNo}/approve`, {
        meaning: this.meaning().trim() || null, password: this.password(), secondFactorCode: this.part11() ? this.code().trim() : null,
        noRetraining: this.waive() ? { reason: waiver } : null,
      });
      return fmt(this.a.approved, { n: n.revisionNo });
    }, (x) => {
      const fe = mapFieldErrors(x, APPROVE_FIELDS);
      if (refusal(x).code === 'retraining_reason_required') fe['waiver'] = refusal(x).detail ?? this.a.noRetrainingReason;
      // 422 required_fields_missing: the dialog says what to complete; each named header field shows its own message
      const missing = missingFields(x);
      if (missing.length) {
        const hm: Record<string, string> = {};
        for (const f of missing) hm[f] = this.d.neededForApproval;
        this.err.set({ ...this.err(), ...hm });
      }
      return fe;
    });
  }

  async newRevision(v: ProcedureView): Promise<void> {
    const note = this.note().trim();
    if (note.length < NOTE_MIN || note.length > NOTE_MAX) {
      this.dErr.set({ note: fmt(this.c.reasonLength, { min: NOTE_MIN, max: NOTE_MAX }) });
      return;
    }
    this.dErr.set({});
    await this.dialogWrite(REVISION_FORM, async () => {
      const made = await this.api.post<{ revisionNo: number }>(`/procedures/${v.id}/revisions`, { revisionNote: note, minorEdit: this.minor() }, { 'X-Client-Operation-Id': this.op });
      return fmt(this.r.created, { n: made?.revisionNo ?? '' });
    }, (x) => mapFieldErrors(x, { revisionNote: 'note', minorEdit: 'note' }));
  }

  async addLink(v: ProcedureView): Promise<void> {
    const e: Record<string, string> = {};
    const loc = this.location().trim();
    if (!this.asset()) e['asset'] = this.d.assetRequired;
    if (!this.linkType()) e['linkType'] = this.d.linkTypeRequired;
    if (loc.length > LOCATION_MAX) e['location'] = fmt(this.d.locationMax, { max: LOCATION_MAX });
    this.dErr.set(e);
    if (Object.keys(e).length) return;
    await this.dialogWrite(LINK_FORM, async () => {
      await this.api.post(`/documents/${v.id}/links`, { targetKind: 'asset', targetId: this.asset()!.id, linkType: this.linkType(), locationText: loc || null });
      return this.d.linked;
    }, (x) => mapFieldErrors(x, { targetId: 'asset', targetKind: 'asset', linkType: 'linkType', locationText: 'location' }));
  }

  async endLink(v: ProcedureView, l: ProcedureLink): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.linkError.set(null);
    this.done.set(null);
    try {
      await this.api.post(`/documents/${v.id}/links/${l.id}/end`, {});
      this.done.set(this.d.linkEnded);
      await this.load();
    } catch (x) {
      this.linkError.set(messageOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  /** A dialog write: the refusal stays in the dialog with the entries kept; success closes it, says so and reads the procedure again. */
  private async dialogWrite(key: string, call: () => Promise<string>, fields: (x: unknown) => Record<string, string>): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.dialogError.set(null);
    this.done.set(null);
    try {
      const message = await call();
      this.op = operationId();
      this.dirty.clear(key);
      this.password.set('');
      this.code.set('');
      this.dialog.set(null);
      this.done.set(message);
      await this.load();
    } catch (x) {
      if (!keepsOperation(x)) this.op = operationId();
      const fe = fields(x);
      if (Object.keys(fe).length) this.dErr.set(fe);
      this.dialogError.set(keepsOperation(x) ? this.c.notSaved : messageOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
