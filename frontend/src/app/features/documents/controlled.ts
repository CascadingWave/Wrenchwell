import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { StatusBadge } from '../../shell/table/status-badge';
import { Ref, listOf, refs, sentence, todayIso } from '../identity/r4-models';

export interface ControlledRow {
  id: string;
  documentId: string;
  title: string;
  documentTypeLabel: string | null;
  siteId?: string | null;
  siteName: string | null;
  ownerUserId?: string;
  ownerName: string | null;
  reviewIntervalMonths?: number;
  reviewDueOn: string;
  lastReviewedOn?: string | null;
  status: string;
  overdue: boolean;
  currentRevisionNo?: number | null;
  rowVersion?: number;
}

interface ConfigList { id: string; name: string; values: { id: string; label: string; active: boolean }[] }

/** Run 9 R5 (PEN-36) words of the controlled register (this lazy chunk only). */
export const CD = {
  title: 'Controlled documents', intro: 'Plans, procedures and other controlled documents with their owner and the next review date.', crumb: 'Documents',
  register: 'Register a document', registerWhy: 'Registering needs the documents create permission.', overdue: 'Overdue review only', filter: 'Filter controlled documents',
  caption: 'Controlled documents', docTitle: 'Title', type: 'Type', site: 'Site', owner: 'Owner', due: 'Review due', last: 'Last reviewed', status: 'Status',
  allSites: 'All sites', overdueChip: 'Overdue', active: 'Active', retired: 'Retired', dash: '-', none: 'No controlled documents.', noneOverdue: 'No document is overdue for review.',
  noneBody: 'Registered documents are listed here with their owner and review date.', loading: 'Loading controlled documents...', what: 'controlled documents',
  reviewed: 'Mark reviewed', reviewedName: 'Mark reviewed: {title}', reviewedDone: 'Review recorded.', failed: 'The change was not saved. Try again.',
  newTitle: 'Register a controlled document', newIntro: 'Every controlled document has an owner and a review interval; the first review date starts the cycle.',
  formLabel: 'Register a controlled document', chooseType: 'Choose a type', chooseOwner: 'Choose the owner', interval: 'Review interval (months)', firstDue: 'First review due',
  description: 'Description', file: 'File', req: 'Required', opt: 'Optional', save: 'Register', cancel: 'Cancel', saving: 'Saving...',
  noTypes: 'No document types are configured. An administrator adds them to the configuration list "Controlled document type".',
  titleRequired: 'Give the title.', typeRequired: 'Choose the document type.', ownerRequired: 'Choose the owner of the document; every controlled document has one.',
  intervalBad: 'Use 1 to 120 months.', dueRequired: 'Give the first review date.', fileRequired: 'Choose the file of the document.', notSaved: 'Not registered',
  saved: 'Controlled document {title} registered.', siteHint: 'Leave empty for a document of the whole organization.',
};

/**
 * Run 9 R5 (PEN-36-AC1; D16): scr-doc-controlled (/documents/controlled, documents.view). The register with owner, review due date and
 * status; "Overdue review only" reads ?overdue=true. "Mark reviewed" (documents.edit) records today's review and moves the due date.
 */
@Component({
  selector: 'ww-controlled-list',
  imports: [RouterLink, StateBanner, StatusBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ t.title }}</h1><p class="ww-sub">{{ t.intro }}</p></div>
      <div class="ww-mainaction">
        @if (canCreate) { <a class="ww-btn ww-btn--primary" routerLink="/documents/controlled/new">{{ t.register }}</a> }
        @else { <button type="button" class="ww-btn" disabled aria-describedby="cd-new-why">{{ t.register }}</button><span class="ww-mainaction-why" id="cd-new-why">{{ t.registerWhy }}</span> }
      </div>
    </div>
    <form class="ww-filters" role="search" [attr.aria-label]="t.filter" (submit)="$event.preventDefault()">
      <div class="ww-check"><input type="checkbox" id="cd-overdue" name="cd-overdue" [checked]="overdue()" (change)="setOverdue($any($event.target).checked)" /><label for="cd-overdue">{{ t.overdue }}</label></div>
    </form>
    @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
    <ww-state [error]="error()" [what]="t.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (!list.length) { <div class="ww-empty"><h2>{{ overdue() ? t.noneOverdue : t.none }}</h2><p>{{ t.noneBody }}</p></div> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ t.caption }}</caption>
          <thead><tr><th scope="col">{{ t.docTitle }}</th><th scope="col">{{ t.type }}</th><th scope="col">{{ t.site }}</th><th scope="col">{{ t.owner }}</th>
            <th scope="col">{{ t.due }}</th><th scope="col">{{ t.last }}</th><th scope="col">{{ t.status }}</th>@if (canEdit) { <th scope="col"><span class="ww-sr">{{ t.reviewed }}</span></th> }</tr></thead>
          <tbody>@for (r of list; track r.id) {
            <tr><td><a class="ww-rec" [routerLink]="['/documents', r.documentId]">{{ r.title }}</a></td><td>{{ r.documentTypeLabel ?? t.dash }}</td><td>{{ r.siteName ?? t.allSites }}</td>
              <td>{{ r.ownerName ?? t.dash }}</td><td>{{ r.reviewDueOn }}</td><td>{{ r.lastReviewedOn ?? t.dash }}</td>
              <td>@if (r.overdue) { <ww-status-badge [label]="t.overdueChip" tone="danger" /> } @else { <ww-status-badge [label]="r.status === 'retired' ? t.retired : t.active" [tone]="r.status === 'retired' ? 'neutral' : 'success'" /> }</td>
              @if (canEdit) { <td>@if (r.status !== 'retired') { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" [attr.aria-label]="reviewName(r)" (click)="review(r)">{{ t.reviewed }}</button> }</td> }</tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ t.loading }}</div> }
  `,
})
export class ControlledListPage implements OnInit {
  readonly t = CD;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly saved = inject(Saved);
  readonly canCreate = this.session.can('documents.create');
  readonly canEdit = this.session.can('documents.edit');
  readonly overdue = signal(false);
  readonly rows = signal<ControlledRow[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  private seq = 0;

  reviewName = (r: ControlledRow) => CD.reviewedName.replace('{title}', r.title);

  ngOnInit(): void {
    void this.load();
  }

  setOverdue(on: boolean): void {
    if (on === this.overdue()) return;
    this.overdue.set(on);
    void this.load();
  }

  async load(): Promise<void> {
    const n = ++this.seq;
    this.error.set(null);
    try {
      const body = await this.api.get<unknown>('/controlled-documents', { overdue: this.overdue() ? true : null });
      if (n === this.seq) this.rows.set(listOf<ControlledRow>(body));
    } catch (x) {
      if (n === this.seq) this.error.set(x as ApiError);
    }
  }

  async review(r: ControlledRow): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.api.post(`/controlled-documents/${r.id}/review`, { reviewedOn: todayIso(), rowVersion: r.rowVersion }); // R5-FIX R5-8
      this.saved.saved(CD.reviewedDone);
      await this.load();
    } catch (x) {
      this.failure.set(sentence(x, CD.failed));
    } finally {
      this.busy.set(false);
    }
  }
}

interface RegisterDraft { title: string; typeId: string; siteId: string; ownerId: string; interval: string; due: string; description: string }

export function validateRegister(d: RegisterDraft, file: File | null): Record<string, string> {
  const e: Record<string, string> = {};
  if (!d.title.trim()) e['title'] = CD.titleRequired;
  if (!d.typeId) e['type'] = CD.typeRequired;
  if (!d.ownerId) e['owner'] = CD.ownerRequired;
  const n = d.interval.trim();
  if (!(/^\d+$/.test(n) && Number(n) >= 1 && Number(n) <= 120)) e['interval'] = CD.intervalBad;
  if (!d.due) e['due'] = CD.dueRequired;
  if (!file) e['file'] = CD.fileRequired;
  return e;
}

const SERVER_FIELD: Record<string, string> = {
  title: 'title', documentTypeValueId: 'type', ownerUserId: 'owner', siteId: 'site', reviewIntervalMonths: 'interval', reviewDueOn: 'due', description: 'description', file: 'file',
};

/**
 * Run 9 R5 (PEN-36-AC2/AC3): scr-doc-controlled-new (/documents/controlled/new, documents.create). Form controlled-document: title, type (the
 * config list "Controlled document type"), site (optional), owner (required: without one nothing is posted), review interval in months, the
 * first review date and the file; a multipart POST /controlled-documents.
 */
@Component({
  selector: 'ww-controlled-new',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/documents/controlled">{{ t.title }}</a></li><li aria-current="page">{{ t.newTitle }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ t.newTitle }}</h1><p class="ww-sub">{{ t.newIntro }}</p></div></div>
    @let e = errors();
    <form class="ww-form ww-card" data-ww-form="controlled-document" [attr.aria-label]="t.formLabel" (submit)="$event.preventDefault(); save()" novalidate>
      @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ t.notSaved }}</h2><p>{{ f }}</p></div></div> }
      <div class="ww-field" [class.is-invalid]="!!e['title']"><label for="cd-t">{{ t.docTitle }} <span class="ww-req">{{ t.req }}</span></label>
        <input class="ww-input" id="cd-t" name="cd-t" type="text" maxlength="200" [value]="d().title" (input)="set('title', $any($event.target).value)" [attr.aria-invalid]="!!e['title']" aria-describedby="cd-t-e" />
        @if (e['title']) { <span class="ww-error" id="cd-t-e">{{ e['title'] }}</span> }</div>
      <div class="ww-field" [class.is-invalid]="!!e['type']"><label for="cd-ty">{{ t.type }} <span class="ww-req">{{ t.req }}</span></label>
        <select class="ww-select" id="cd-ty" name="cd-ty" [value]="d().typeId" (change)="set('typeId', $any($event.target).value)" [attr.aria-invalid]="!!e['type']" aria-describedby="cd-ty-e">
          <option value="">{{ t.chooseType }}</option>
          @for (o of types(); track o.id) { <option [value]="o.id">{{ o.name }}</option> }
        </select>
        @if (typesLoaded() && !types().length) { <span class="ww-hint">{{ t.noTypes }}</span> }
        @if (e['type']) { <span class="ww-error" id="cd-ty-e">{{ e['type'] }}</span> }</div>
      <div class="ww-field" [class.is-invalid]="!!e['site']"><label for="cd-s">{{ t.site }} <span class="ww-req">{{ t.opt }}</span></label>
        <select class="ww-select" id="cd-s" name="cd-s" [value]="d().siteId" (change)="set('siteId', $any($event.target).value)" aria-describedby="cd-s-h cd-s-e">
          <option value="">{{ t.allSites }}</option>
          @for (s of sites; track s.id) { <option [value]="s.id">{{ s.name }}</option> }
        </select><span class="ww-hint" id="cd-s-h">{{ t.siteHint }}</span>
        @if (e['site']) { <span class="ww-error" id="cd-s-e">{{ e['site'] }}</span> }</div>
      <div class="ww-field" [class.is-invalid]="!!e['owner']"><label for="cd-o">{{ t.owner }} <span class="ww-req">{{ t.req }}</span></label>
        <select class="ww-select" id="cd-o" name="cd-o" [value]="d().ownerId" (change)="set('ownerId', $any($event.target).value)" [attr.aria-invalid]="!!e['owner']" aria-describedby="cd-o-e">
          <option value="">{{ t.chooseOwner }}</option>
          @for (p of people(); track p.id) { <option [value]="p.id">{{ p.name }}</option> }
        </select>
        @if (e['owner']) { <span class="ww-error" id="cd-o-e">{{ e['owner'] }}</span> }</div>
      <div class="ww-grid2">
        <div class="ww-field" [class.is-invalid]="!!e['interval']"><label for="cd-i">{{ t.interval }} <span class="ww-req">{{ t.req }}</span></label>
          <input class="ww-input" id="cd-i" name="cd-i" type="text" inputmode="numeric" maxlength="3" [value]="d().interval" (input)="set('interval', $any($event.target).value)" [attr.aria-invalid]="!!e['interval']" aria-describedby="cd-i-e" />
          @if (e['interval']) { <span class="ww-error" id="cd-i-e">{{ e['interval'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="!!e['due']"><label for="cd-d">{{ t.firstDue }} <span class="ww-req">{{ t.req }}</span></label>
          <input class="ww-input" id="cd-d" name="cd-d" type="date" [value]="d().due" (input)="set('due', $any($event.target).value)" (change)="set('due', $any($event.target).value)" [attr.aria-invalid]="!!e['due']" aria-describedby="cd-d-e" />
          @if (e['due']) { <span class="ww-error" id="cd-d-e">{{ e['due'] }}</span> }</div>
      </div>
      <div class="ww-field" [class.is-invalid]="!!e['description']"><label for="cd-desc">{{ t.description }} <span class="ww-req">{{ t.opt }}</span></label>
        <textarea class="ww-textarea" id="cd-desc" name="cd-desc" maxlength="2000" [value]="d().description" (input)="set('description', $any($event.target).value)" aria-describedby="cd-desc-e"></textarea>
        @if (e['description']) { <span class="ww-error" id="cd-desc-e">{{ e['description'] }}</span> }</div>
      <div class="ww-field" [class.is-invalid]="!!e['file']"><label for="cd-f">{{ t.file }} <span class="ww-req">{{ t.req }}</span></label>
        <input class="ww-input" id="cd-f" name="cd-f" type="file" (change)="pick($any($event.target).files)" [attr.aria-invalid]="!!e['file']" aria-describedby="cd-f-e" />
        @if (e['file']) { <span class="ww-error" id="cd-f-e">{{ e['file'] }}</span> }</div>
      @if (busy()) { <div role="status" class="ww-loading">{{ t.saving }}</div> }
      <div class="ww-formfoot">
        <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ t.save }}</button>
        <a class="ww-btn" routerLink="/documents/controlled">{{ t.cancel }}</a>
      </div>
    </form>
  `,
})
export class ControlledNewPage implements OnInit {
  readonly t = CD;
  readonly formKey = 'controlled-document';
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  readonly sites = this.session.me()?.sites ?? [];
  readonly types = signal<Ref[]>([]);
  readonly typesLoaded = signal(false);
  readonly people = signal<Ref[]>([]);
  readonly d = signal<RegisterDraft>({ title: '', typeId: '', siteId: '', ownerId: '', interval: '', due: '', description: '' });
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  private file: File | null = null;

  ngOnInit(): void {
    void this.api.get<ConfigList[]>('/config/lists').then(
      (lists) => {
        const list = (Array.isArray(lists) ? lists : listOf<ConfigList>(lists)).find((l) => l.name?.toLowerCase() === 'controlled document type');
        this.types.set((list?.values ?? []).filter((v) => v.active).map((v) => ({ id: v.id, name: v.label })));
        this.typesLoaded.set(true);
      },
      () => this.typesLoaded.set(true),
    );
    void refs(this.api, '/users', { pageSize: 200, status: 'active' }).then((p) => this.people.set(p));
  }

  set(key: keyof RegisterDraft, value: string): void {
    this.d.update((d) => ({ ...d, [key]: value }));
  }

  pick(files: FileList | null): void {
    this.file = files?.[0] ?? null;
  }

  async save(): Promise<void> {
    if (this.busy()) return;
    this.failure.set(null);
    const d = this.d();
    const errs = validateRegister(d, this.file);
    this.errors.set(errs);
    if (Object.keys(errs).length) {
      setTimeout(() => document.querySelector<HTMLElement>('form[data-ww-form="controlled-document"] .is-invalid input, form[data-ww-form="controlled-document"] .is-invalid select')?.focus());
      return;
    }
    const fd = new FormData();
    fd.append('title', d.title.trim());
    fd.append('documentTypeValueId', d.typeId);
    if (d.siteId) fd.append('siteId', d.siteId);
    fd.append('ownerUserId', d.ownerId);
    fd.append('reviewIntervalMonths', d.interval.trim());
    fd.append('reviewDueOn', d.due);
    if (d.description.trim()) fd.append('description', d.description.trim());
    fd.append('file', this.file!, this.file!.name);
    this.busy.set(true);
    try {
      await this.api.post('/controlled-documents', fd);
      this.dirty.clear(this.formKey);
      this.saved.saved(CD.saved.replace('{title}', d.title.trim()));
      await this.router.navigateByUrl('/documents/controlled');
    } catch (x) {
      const fields = x instanceof ApiError ? x.fieldErrors() : {};
      const mine: Record<string, string> = {};
      for (const [k, v] of Object.entries(fields)) if (SERVER_FIELD[k]) mine[SERVER_FIELD[k]] = v;
      if (Object.keys(mine).length) this.errors.set(mine);
      else this.failure.set(sentence(x, CD.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
