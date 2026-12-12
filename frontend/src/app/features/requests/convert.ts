import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { rq } from '../../core/strings/requests';
import { rq2 } from '../../core/strings/requests-r2b';
import { rq3 } from '../../core/strings/requests-r3a';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { CreateAttempt, isRetryableFailure } from '../work-orders/client-id';
import { WoAssetPicker, WoPickedAsset } from '../work-orders/wo-asset-picker';
import { WorkOrderLookups } from '../work-orders/models';
import { WRQ_CONVERT_FORM } from './form-keys';
import { displayReference } from './models';
import { RequestDetailR3, codeOfProblem, workOrderIdOfAnswer, workOrderIdOfProblem, workOrderOf } from './models-r3a';

interface ConvertDraft {
  typeId: string;
  priorityId: string;
  title: string;
}

interface PendingConvert {
  body: Record<string, unknown>;
  headers: Record<string, string>;
}

/** The statuses a request is converted from (spec 4.4 T14; the server decides again). */
const CONVERTIBLE = ['new', 'in_review', 'needs_information'];
const TITLE_MIN = 3;
const TITLE_MAX = 200;

/**
 * scr-wrq-convert (/requests/:id/convert; WRQ-13, WOM-01 AC1, F41). A page (the UI spec's default state): what carries
 * over unchanged (description and location, photos, comments with their visibility, the requester link), the work order
 * type and the priority (required; the requester's suggested urgency is shown as a hint only, never copied as the
 * priority), the title (from the request) and optional assets. Create work order posts once with a client operation id
 * (X-Client-Operation-Id, the MOB-08 pattern): a lost answer offers Try again with the SAME id and body, so a retry can
 * never create a second order. 409 asset_retired_choose asks to confirm the retired asset; 409 already_converted names
 * the existing order; the request's safety flag is shown as carried over. Without work_orders.create the page shows its
 * denied state. Cancel forgets the form's unsaved state and returns to the request.
 */
@Component({
  selector: 'ww-request-convert',
  imports: [RouterLink, WoAssetPicker],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host { display: block; min-width: 0; }
    .ww-cv-assets { list-style: none; padding: 0; margin: 0 0 var(--ww-s2); display: flex; flex-wrap: wrap; gap: var(--ww-s2); }
    .ww-cv-assets button { min-width: 44px; min-height: 44px; }
    .ww-form input[type="text"], .ww-form select { max-width: 100%; box-sizing: border-box; }
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/requests">{{ c2.crumbRequests }}</a></li>
      <li><a [routerLink]="['/requests', id]">{{ ref() || c.dash }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1>@if (ref()) { <p class="ww-sub">{{ intro() }}</p> }</div></div>

    @if (!canCreate) {
      <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
    } @else if (loadError(); as e) {
      @if (e.kind === 'not-found' || e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ c2Detail.notFoundTitle }}</h2><p>{{ c2Detail.notFoundBody }}</p>
            <div class="ww-actions"><a class="ww-btn" routerLink="/requests">{{ c2Detail.back }}</a></div></div></div>
      } @else {
        <div class="ww-banner ww-banner--unavailable" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
          <div><h2>{{ s.unavailableTitle }}</h2><p>{{ s.unavailableBody }}</p>
            <div class="ww-actions"><button type="button" class="ww-btn" (click)="load()">{{ c.tryAgain }}</button></div></div></div>
      }
    } @else if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
    } @else if (r(); as v) {
      @if (already(); as o) {
        <div class="ww-banner ww-banner--error" role="alert" id="cv-state" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.alreadyTitle }}</h2><p>{{ o.number ? fmtAlready(o.number) : s.alreadyNoNumber }}</p>
            @if (canSeeOrders) { <div class="ww-actions"><a class="ww-btn" [routerLink]="['/work-orders', o.id]">{{ o.number ? fmtOpen(o.number) : s.openOrderPlain }}</a></div> }</div></div>
      } @else if (!open()) {
        <div class="ww-banner ww-banner--error" role="alert" id="cv-state" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.closedTitle }}</h2><p>{{ closedText() }}</p>
            <div class="ww-actions"><a class="ww-btn" [routerLink]="['/requests', id]">{{ ref() }}</a></div></div></div>
      } @else {
        @if (errorCount()) {
          <div class="ww-banner ww-banner--error" role="alert" id="cv-errors" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
            <div><h2>{{ errorTitle() }}</h2><ul>@for (m of errorList(); track m) { <li>{{ m }}</li> }</ul></div></div>
        }
        @if (pending()) {
          <div class="ww-banner ww-banner--error" role="alert" id="cv-fail" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
            <div><h2>{{ s.notCreatedTitle }}</h2><p>{{ s.notCreatedRetry }}</p>
              <div class="ww-actions"><button type="button" class="ww-btn" [disabled]="busy()" (click)="retry()">{{ c.tryAgain }}</button></div></div></div>
        } @else if (failure()) {
          <div class="ww-banner ww-banner--error" role="alert" id="cv-fail" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
            <div><h2>{{ s.notCreatedTitle }}</h2><p>{{ failure() }}</p></div></div>
        }
        @if (retired()) {
          <div class="ww-banner ww-banner--hold" role="alert" id="cv-retired" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
            <div><h2>{{ s.retiredTitle }}</h2><p>{{ retiredText() }}</p>
              <div class="ww-actions"><button type="button" class="ww-btn" [disabled]="busy()" (click)="save(true)">{{ s.retiredConfirm }}</button></div></div></div>
        }
        <form class="ww-form" [attr.data-ww-form]="formKey" [attr.aria-label]="s.formLabel" novalidate (submit)="$event.preventDefault(); save(false)">
          <div class="ww-card"><h2>{{ s.carried }}</h2>
            <ul>
              <li>{{ whereLine() }}</li>
              @if (photoCount()) { <li>{{ photoLine() }}</li> }
              @if (commentCounts().total) { <li>{{ commentLine() }}</li> }
              @if (v.contactName || v.contactEmail || v.requesterName) { <li>{{ s.carriedLink }}</li> }
            </ul></div>
          <div class="ww-field" [class.is-invalid]="!!e()['type']"><label for="cv-type">{{ s.type }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="cv-type" name="cv-type" (change)="set('typeId', $any($event.target).value)" [attr.aria-invalid]="!!e()['type']" aria-describedby="cv-type-h cv-type-e">
              <option value="" [selected]="!d().typeId">{{ s.chooseType }}</option>
              @for (t of lookups()?.types ?? []; track t.valueId) { <option [value]="t.valueId" [selected]="t.valueId === d().typeId">{{ t.label }}</option> }
            </select>
            <span class="ww-hint" id="cv-type-h">{{ s.typeHint }}</span>
            @if (e()['type']) { <span class="ww-error" id="cv-type-e">{{ e()['type'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e()['priority']"><label for="cv-pri">{{ s.priority }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="cv-pri" name="cv-pri" (change)="set('priorityId', $any($event.target).value)" [attr.aria-invalid]="!!e()['priority']" aria-describedby="cv-pri-h cv-pri-e">
              <option value="" [selected]="!d().priorityId">{{ s.choosePriority }}</option>
              @for (p of priorities(); track p.valueId) { <option [value]="p.valueId" [selected]="p.valueId === d().priorityId">{{ p.label }}</option> }
            </select>
            <span class="ww-hint" id="cv-pri-h">{{ priorityHint() }}</span>
            @if (e()['priority']) { <span class="ww-error" id="cv-pri-e">{{ e()['priority'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e()['title']"><label for="cv-title">{{ s.titleLabel }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="cv-title" name="cv-title" type="text" [attr.maxlength]="titleMax" [value]="d().title" (input)="set('title', $any($event.target).value)"
              [attr.aria-invalid]="!!e()['title']" aria-describedby="cv-title-h cv-title-e" />
            <span class="ww-hint" id="cv-title-h">{{ s.titleHint }}</span>
            @if (e()['title']) { <span class="ww-error" id="cv-title-e">{{ e()['title'] }}</span> }</div>
          <fieldset class="ww-fieldset" [class.is-invalid]="!!e()['assets']" aria-describedby="cv-assets-h cv-assets-e"><legend>{{ s.assets }} <span class="ww-req">{{ c.opt }}</span></legend>
            <p class="ww-hint" id="cv-assets-h">{{ s.assetsHint }}</p>
            @if (assets().length) {
              <ul class="ww-cv-assets">
                @for (a of assets(); track a.id) { <li class="ww-fchip">{{ a.label }}<button type="button" [attr.aria-label]="removeName(a)" (click)="removeAsset(a.id)">&#10005;</button></li> }
              </ul>
            } @else { <p class="ww-muted">{{ s.noAssets }}</p> }
            <ww-wo-asset-picker (picked)="addAsset($event)" />
            @if (e()['assets']) { <span class="ww-error" id="cv-assets-e">{{ e()['assets'] }}</span> }
          </fieldset>
          @if (v.safetyFlag) {
            <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
              <div><h2>{{ s.safetyTitle }}</h2><p>{{ s.safetyBody }}</p></div></div>
          }
          <p class="ww-hint">{{ s.noAssign }}</p>
          @if (busy()) { <p role="status" class="ww-loading">{{ s.working }}</p> }
          <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.submit }}</button>
            <button class="ww-btn" type="button" (click)="cancel()">{{ c.cancel }}</button></div>
        </form>
      }
    }
  `,
})
export class RequestConvertPage implements OnInit {
  readonly s = rq3.convert;
  readonly c = rq3.common;
  readonly c2 = rq2.common;
  readonly c2Detail = rq2.detail;
  readonly formKey = WRQ_CONVERT_FORM;
  readonly titleMax = TITLE_MAX;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly savedFb = inject(Saved);
  private readonly attempt = new CreateAttempt();
  readonly canCreate = this.session.can('work_orders.create');
  readonly canSeeOrders = this.session.can('work_orders.view');
  id = '';

  readonly r = signal<RequestDetailR3 | null>(null);
  readonly lookups = signal<WorkOrderLookups | null>(null);
  readonly loading = signal(true);
  readonly loadError = signal<ApiError | null>(null);
  readonly d = signal<ConvertDraft>({ typeId: '', priorityId: '', title: '' });
  readonly assets = signal<WoPickedAsset[]>([]);
  readonly e = signal<Record<string, string>>({});
  readonly busy = signal(false);
  readonly failure = signal('');
  readonly pending = signal<PendingConvert | null>(null);
  readonly retired = signal<string | null>(null);
  readonly alreadyFrom409 = signal<{ id: string; number: string | null } | null>(null);

  readonly ref = computed(() => displayReference(this.r()?.referenceCode ?? ''));
  readonly intro = computed(() => fmt(this.s.intro, { ref: this.ref() }));
  readonly open = computed(() => CONVERTIBLE.includes(this.r()?.status ?? ''));
  readonly already = computed(() => {
    const from409 = this.alreadyFrom409();
    if (from409) return from409;
    const o = workOrderOf(this.r());
    return o ? { id: o.id, number: o.number ?? null } : null;
  });
  readonly closedText = computed(() => fmt(this.s.closedBody, { status: rq2.status[this.r()?.status ?? ''] ?? this.r()?.statusLabel ?? '' }));
  readonly priorities = computed(() => [...(this.lookups()?.priorities ?? [])].sort((a, b) => a.rank - b.rank));
  readonly priorityHint = computed(() => {
    const u = this.r()?.suggestedUrgency ?? '';
    return fmt(this.s.priorityHint, { urgency: rq.urgency[u] ?? (u || this.s.urgencyUnknown) });
  });
  readonly whereLine = computed(() => fmt(this.s.carriedWhere, { location: this.r()?.locationLabel ?? '' }));
  readonly photoCount = computed(() => this.r()?.attachments?.length ?? 0);
  readonly photoLine = computed(() => (this.photoCount() === 1 ? this.s.carriedPhotosOne : fmt(this.s.carriedPhotos, { count: this.photoCount() })));
  readonly commentCounts = computed(() => {
    const list = this.r()?.comments ?? [];
    const visible = list.filter((m) => m.visibility === 'requester').length;
    return { total: list.length, visible, internal: list.length - visible };
  });
  readonly commentLine = computed(() => fmt(this.s.carriedComments, { count: this.commentCounts().total, internal: this.commentCounts().internal, visible: this.commentCounts().visible }));
  readonly errorList = computed(() => Object.values(this.e()));
  readonly errorCount = computed(() => this.errorList().length);
  readonly errorTitle = computed(() => (this.errorCount() === 1 ? this.c.fixField : fmt(this.c.fixFields, { count: this.errorCount() })));
  readonly retiredText = computed(() => this.retired() || this.s.retiredBody);

  fmtAlready = (number: string) => fmt(this.s.alreadyBody, { number });
  fmtOpen = (number: string) => fmt(this.s.openOrder, { number });
  removeName = (a: WoPickedAsset) => fmt(this.s.removeAsset, { asset: a.label });

  ngOnInit(): void {
    this.id = this.route.snapshot.paramMap.get('id') ?? '';
    if (this.canCreate) void this.load();
    else this.loading.set(false);
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.loadError.set(null);
    try {
      const [v, lk] = await Promise.all([
        this.api.get<RequestDetailR3>(`/requests/${encodeURIComponent(this.id)}`),
        this.api.get<WorkOrderLookups>('/work-orders/lookups'),
      ]);
      this.r.set(v);
      this.lookups.set(lk);
      this.d.set({ typeId: '', priorityId: '', title: (v.description ?? '').replace(/\s+/g, ' ').trim().slice(0, TITLE_MAX) });
      this.assets.set(v.assetId && v.assetName ? [{ id: v.assetId, label: v.assetName, name: v.assetName, safetyCritical: false }] : []);
    } catch (x) {
      this.loadError.set(x as ApiError);
    } finally {
      this.loading.set(false);
    }
  }

  set<K extends keyof ConvertDraft>(key: K, value: ConvertDraft[K]): void {
    this.d.update((d) => ({ ...d, [key]: value }));
    this.changed();
  }

  /** The entries changed: the next create is a new attempt (a new client operation id), and a pending retry is dropped. */
  private changed(): void {
    this.attempt.reset();
    this.pending.set(null);
    this.retired.set(null);
  }

  addAsset(a: WoPickedAsset | null): void {
    if (!a || this.assets().some((x) => x.id === a.id)) return;
    this.assets.update((list) => [...list, a]);
    this.changed();
  }

  removeAsset(id: string): void {
    this.assets.update((list) => list.filter((a) => a.id !== id));
    this.changed();
  }

  private validate(): Record<string, string> {
    const d = this.d();
    const e: Record<string, string> = {};
    if (!d.typeId) e['type'] = this.s.typeRequired;
    if (!d.priorityId) e['priority'] = this.s.priorityRequired;
    const t = d.title.trim();
    if (t.length < TITLE_MIN || t.length > TITLE_MAX) e['title'] = this.s.titleRequired;
    return e;
  }

  async save(confirmRetired: boolean): Promise<void> {
    if (this.busy()) return;
    const v = this.r();
    if (!v) return;
    this.failure.set('');
    const e = this.validate();
    this.e.set(e);
    if (Object.keys(e).length) {
      const first = e['type'] ? 'cv-type' : e['priority'] ? 'cv-pri' : 'cv-title';
      setTimeout(() => document.getElementById(first)?.focus());
      return;
    }
    if (confirmRetired) this.attempt.reset(); // a different payload: a new attempt
    const d = this.d();
    await this.send({
      body: {
        typeId: d.typeId, priorityId: d.priorityId, locationId: v.locationId ?? null, assetIds: this.assets().map((a) => a.id), title: d.title.trim(),
        description: v.description ?? null, plannedStart: null, confirmRetiredAsset: confirmRetired || null,
      },
      headers: this.attempt.headers(),
    });
  }

  /** MOB-08 Try again: the same body and the same X-Client-Operation-Id as the call whose answer was lost. */
  async retry(): Promise<void> {
    const call = this.pending();
    if (call) await this.send(call);
  }

  private async send(call: PendingConvert): Promise<void> {
    this.busy.set(true);
    try {
      const answer = await this.api.post<{ id?: string; number?: string; workOrderId?: string; workOrder?: { id?: string; number?: string } }>(
        `/requests/${encodeURIComponent(this.id)}/convert`, call.body, call.headers);
      const o = workOrderIdOfAnswer(answer);
      this.attempt.reset();
      this.pending.set(null);
      this.dirty.clear(this.formKey);
      this.savedFb.saved(fmt(this.s.created, { number: o?.number ?? '', ref: this.ref() }).trim());
      await this.router.navigate(['/requests', this.id]);
    } catch (x) {
      this.fail(x, call);
    } finally {
      this.busy.set(false);
    }
  }

  private fail(x: unknown, call: PendingConvert): void {
    if (!(x instanceof ApiError)) throw x;
    if (isRetryableFailure(x)) {
      this.pending.set(call);
      setTimeout(() => document.getElementById('cv-fail')?.focus());
      return;
    }
    const code = codeOfProblem(x);
    if (code.includes('already_converted')) {
      this.alreadyFrom409.set(workOrderIdOfProblem(x) ?? { id: '', number: null });
      this.dirty.clear(this.formKey);
      setTimeout(() => document.getElementById('cv-state')?.focus());
      return;
    }
    if (code.includes('asset_retired')) {
      this.retired.set(x.problem?.detail ?? null);
      setTimeout(() => document.getElementById('cv-retired')?.focus());
      return;
    }
    const fe = x.fieldErrors();
    const mapped: Record<string, string> = {};
    for (const [k, m] of Object.entries(fe)) {
      const n = k.toLowerCase();
      if (n.includes('type')) mapped['type'] = m;
      else if (n.includes('priority')) mapped['priority'] = m;
      else if (n.includes('title')) mapped['title'] = m;
      else if (n.includes('asset')) mapped['assets'] = m;
    }
    if (Object.keys(mapped).length) {
      this.e.set(mapped);
      setTimeout(() => document.getElementById('cv-errors')?.focus());
      return;
    }
    if (x.kind === 'conflict') {
      void this.load();
    }
    this.failure.set(x.problem?.detail || this.s.notCreatedBody);
    setTimeout(() => document.getElementById('cv-fail')?.focus());
  }

  cancel(): void {
    this.dirty.clear(this.formKey);
    void this.router.navigate(['/requests', this.id]);
  }
}
