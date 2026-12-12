import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { PROJECT_LABEL, PROJECT_NONE, ProjectPick, projectPicks, projectsForCreate } from './wo-project-pick';
import { wo } from '../../core/strings/work-orders';
import { DirtyTracker } from '../../shell/dirty';
import { RestoreForm } from '../../shell/restore-form';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { CreateAttempt, REPLAYED_HEADER, isRetryableFailure } from './client-id';
import { WOM_ADD_FORM } from './form-keys';
import { WoAssetPicker, WoPickedAsset } from './wo-asset-picker';
import { LookupCustomField, WorkOrderLookups, WorkOrderTypeView, WorkOrderView, levelText, orNull, problemCode, problemDetail, problemField } from './models';
import { CustomDraft, WoCustomFields, customErrorsOf, customValuesOf, validateCustom } from './wo-custom-fields';
import { wo4 } from '../../core/strings/work-orders-r4a';
import { WorkOrderTemplateView } from '../checklists/models';
import { w7 } from '../../core/strings/work-orders-r7a';
import { plannedError } from './models-r7a';

/** R4a (WOM-13, spec 6): a checklist that fits the chosen type and assets (GET /work-orders/lookups checklistCandidates). */
export interface ChecklistCandidate { templateId?: string; id?: string; name: string; autoAttach: boolean }

/** The lookups fields R4a adds (absent on an older server answer). */
interface R4aLookups { workOrderTemplates?: WorkOrderTemplateView[] | null; checklistCandidates?: ChecklistCandidate[] | null }

const candidateId = (c: ChecklistCandidate) => c.templateId ?? c.id ?? '';

/** A type as the add form offers it: the lookup's fields plus approvalRequired when the type settings could be read. */
export interface AddFormType {
  valueId: string;
  code: string;
  label: string;
  closeoutLevel: string | null;
  approvalRequired: boolean;
}

/** One create call kept for a Retry: the exact body (with its id) and headers that were sent. */
export interface PendingCreate {
  body: Record<string, unknown> & { id: string };
  headers: Record<string, string>;
  submitAfter: boolean;
}

export interface WorkOrderDraft {
  title: string;
  description: string;
  typeId: string;
  priorityId: string;
  locationId: string;
  dueDate: string;
}

/** Client checks before any call (the server repeats every one). Keys are the form's field keys. */
export function validateWorkOrder(d: WorkOrderDraft): Record<string, string> {
  const e: Record<string, string> = {};
  const title = d.title.trim();
  if (!title) e['title'] = wo.add.titleRequired;
  else if (title.length < 3 || title.length > 200) e['title'] = wo.add.titleLength;
  if (d.description.trim().length > 4000) e['description'] = wo.add.descriptionLong;
  if (!d.typeId) e['type'] = wo.add.typeRequired;
  if (!d.priorityId) e['priority'] = wo.add.priorityRequired;
  if (!d.locationId) e['location'] = wo.add.locationRequired;
  return e;
}

/** The server's field names mapped to this form's field keys. */
const FIELD_OF: Record<string, string> = {
  title: 'title', description: 'description', typeId: 'type', priorityId: 'priority', locationId: 'location', assetIds: 'assets', dueDate: 'due',
  plannedWork: 'planned',
};

/**
 * scr-wom-add (/work-orders/new; WOM-02, WOM-03, WOM-08): one form. Location (the site comes from it), optional assets,
 * type (its closeout level is shown and snapshotted by the server), priority from the API, title, description and due
 * date. Save as Draft creates the order with a client UUIDv7 sent as body id and X-Client-Operation-Id (one id per
 * attempt, reused on a retry); the number is assigned by the server and the detail opens. Cancel discards the entries.
 * R1b: the form data comes from GET /work-orders/lookups and assets from GET /work-orders/asset-search with typed code
 * entry (MOB-02-AC4; no configuration.view or assets.view needed). MOB-08: when the save fails with no answer or a 5xx,
 * "Not saved" shows with Retry, which resends the SAME body and X-Client-Operation-Id; the entries stay; a replayed
 * answer (Idempotent-Replayed) opens the order that was already saved.
 * R2b WOM-40 (F38): the organization's work order custom fields follow the other fields; the chosen type decides which are
 * required now (create) or later (start, closeout: said under the field), read from GET /work-orders/lookups?typeId=.
 * A required field left empty is refused at the field before any call (the server checks again: 422
 * custom_field_required) and the entries stay. The source of the order is set by the server (manual; F37).
 */
@Component({
  selector: 'ww-wo-add',
  imports: [RouterLink, StateBanner, WoAssetPicker, WoCustomFields, RestoreForm],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'ww-wo' },
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/work-orders">{{ wo.list.title }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (!canCreate) {
      <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
    } @else if (loadError(); as e) {
      <ww-state [error]="e" [what]="s.what" (retry)="load()" />
    } @else if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
    } @else {
      @if (summary()) {
        <div class="ww-banner ww-banner--error" role="alert" id="sum-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ summary() }}</h2><p>{{ c.fixBelow }}</p></div></div>
      }
      @if (pending()) {
        <div class="ww-banner ww-banner--error" role="alert" id="fail-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.notSavedTitle }}</h2><p>{{ s.notSavedRetry }}</p>
            <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="retry()">{{ s.retry }}</button></div></div></div>
      } @else if (failure(); as f) {
        <div class="ww-banner ww-banner--error" role="alert" id="fail-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.errorTitle }}</h2><p>{{ f }}</p></div></div>
      }
      @if (safetyType()) {
        <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
          <div><h2>{{ s.safetyTitle }}</h2><p>{{ s.safetyBody }}</p></div></div>
      }
      @let e = errors();
      <form class="ww-form" wwRestore [attr.data-ww-form]="formKey" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); save(false)" (input)="changed()" (change)="changed()" novalidate>
        <div class="ww-field"><label for="wsrc">{{ r4.createFrom }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="wsrc" name="wsrc" (change)="setSource($any($event.target).value)">
            <option value="scratch" [selected]="source() === 'scratch'">{{ r4.scratch }}</option>
            <option value="template" [selected]="source() === 'template'">{{ r4.template }}</option>
          </select></div>
        @if (source() === 'template') {
          <div class="ww-field" [class.is-invalid]="e['template']"><label for="wtpl">{{ r4.template }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="wtpl" name="wtpl" (change)="useTemplate($any($event.target).value)" [attr.aria-invalid]="!!e['template']" aria-describedby="wtpl-h wtpl-c wtpl-e">
              <option value="" [selected]="!templateId()">{{ r4.chooseTemplate }}</option>
              @for (t of templates(); track t.id) { <option [value]="t.id" [selected]="t.id === templateId()">{{ t.name }}</option> }
            </select>
            <span class="ww-hint" id="wtpl-h">{{ templates().length ? r4.templateHint : r4.noTemplates }}</span>
            @if (templateChecklist(); as tc) { <span class="ww-hint" id="wtpl-c">{{ tc }}</span> }
            @if (e['template']) { <span class="ww-error" id="wtpl-e">{{ e['template'] }}</span> }</div>
        }
        <div class="ww-field" [class.is-invalid]="e['title']"><label for="wt">{{ s.titleLabel }} <span class="ww-req">{{ c.req }}</span></label>
          <input class="ww-input" id="wt" name="wt" type="text" maxlength="200" [value]="d().title" (input)="set('title', $any($event.target).value)"
            [attr.aria-invalid]="!!e['title']" aria-describedby="wt-e" />
          @if (e['title']) { <span class="ww-error" id="wt-e">{{ e['title'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="e['description']"><label for="wd">{{ s.description }} <span class="ww-req">{{ c.opt }}</span></label>
          <textarea class="ww-textarea" id="wd" name="wd" rows="4" maxlength="4000" [value]="d().description" (input)="set('description', $any($event.target).value)"
            [attr.aria-invalid]="!!e['description']" aria-describedby="wd-e"></textarea>
          @if (e['description']) { <span class="ww-error" id="wd-e">{{ e['description'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="e['type']"><label for="wty">{{ s.type }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="wty" name="wty" (change)="set('typeId', $any($event.target).value)" [attr.aria-invalid]="!!e['type']" aria-describedby="wty-h wty-l wty-e">
            <option value="" [selected]="!d().typeId">{{ s.chooseType }}</option>
            @for (t of types(); track t.valueId) { <option [value]="t.valueId" [selected]="t.valueId === d().typeId">{{ t.label }}</option> }
          </select>
          <span class="ww-hint" id="wty-h">{{ s.typeHint }}</span>
          @if (chosenType(); as t) { <span class="ww-hint" id="wty-l">{{ levelLine(t) }}</span> }
          @if (e['type']) { <span class="ww-error" id="wty-e">{{ e['type'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="e['priority']"><label for="wpr">{{ s.priority }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="wpr" name="wpr" (change)="set('priorityId', $any($event.target).value)" [attr.aria-invalid]="!!e['priority']" aria-describedby="wpr-h wpr-e">
            <option value="" [selected]="!d().priorityId">{{ s.choosePriority }}</option>
            @for (p of priorities(); track p.valueId) { <option [value]="p.valueId" [selected]="p.valueId === d().priorityId">{{ p.label }}</option> }
          </select>
          @if (!priorities().length) { <span class="ww-hint" id="wpr-h">{{ s.noPriorities }}</span> }
          @if (e['priority']) { <span class="ww-error" id="wpr-e">{{ e['priority'] }}</span> }</div>
        <!-- R7a WOM-07 AC1 (F128, F133): required, no default; the rule is the form's (the API keeps accepting null) -->
        <fieldset class="ww-fieldset" [class.is-invalid]="e['planned']" aria-describedby="wpl-h wpl-e"><legend>{{ r7.planned }} <span class="ww-req">{{ c.req }}</span></legend>
          <p class="ww-hint" id="wpl-h">{{ r7.plannedHint }}</p>
          <div class="ww-radio"><input type="radio" id="wpl-1" name="wpl" value="planned" [checked]="planned() === true" (input)="syncPlanned()" (change)="planned.set(true)"
            [attr.aria-invalid]="!!e['planned']" /><label for="wpl-1">{{ r7.plannedWork }}</label></div>
          <div class="ww-radio"><input type="radio" id="wpl-2" name="wpl" value="unplanned" [checked]="planned() === false" (input)="syncPlanned()" (change)="planned.set(false)"
            [attr.aria-invalid]="!!e['planned']" /><label for="wpl-2">{{ r7.unplannedWork }}</label></div>
          @if (e['planned']) { <span class="ww-error" id="wpl-e">{{ e['planned'] }}</span> }
        </fieldset>
        <div class="ww-field" [class.is-invalid]="e['location']"><label for="wl">{{ s.location }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="wl" name="wl" (change)="set('locationId', $any($event.target).value)" [attr.aria-invalid]="!!e['location']" aria-describedby="wl-h wl-e">
            <option value="" [selected]="!d().locationId">{{ s.chooseLocation }}</option>
            @for (l of locations(); track l.id) { <option [value]="l.id" [selected]="l.id === d().locationId">{{ l.path }}</option> }
          </select>
          <span class="ww-hint" id="wl-h">{{ s.locationHint }}</span>
          @if (e['location']) { <span class="ww-error" id="wl-e">{{ e['location'] }}</span> }</div>
        <fieldset class="ww-fieldset" [class.is-invalid]="e['assets']" aria-describedby="wa-hint wa-err"><legend>{{ s.assets }} <span class="ww-req">{{ c.opt }}</span></legend>
          <p class="ww-hint" id="wa-hint">{{ s.assetsHint }}</p>
          @if (assets().length) {
            <ul class="ww-chip-set ww-wo-assets">
              @for (a of assets(); track a.id) {
                <li class="ww-fchip">{{ a.label }}<button type="button" [attr.aria-label]="removeName(a)" (click)="removeAsset(a.id)">&#10005;</button></li>
              }
            </ul>
          } @else { <p class="ww-muted">{{ s.noAssets }}</p> }
          <ww-wo-asset-picker (picked)="addAsset($event)" />
          @if (e['assets']) { <span class="ww-error" id="wa-err">{{ e['assets'] }}</span> }
        </fieldset>
        @if (autoNames(); as an) { <p class="ww-hint">{{ an }}</p> }
        @if (choosable().length > 1) {
          <fieldset class="ww-fieldset" aria-describedby="wck-h"><legend>{{ r4.checklists }} <span class="ww-req">{{ c.opt }}</span></legend>
            <p class="ww-hint" id="wck-h">{{ r4.checklistsHint }}</p>
            @for (k of choosable(); track $index) {
              <div class="ww-check"><input type="checkbox" [id]="'wck-' + $index" [name]="'wck-' + $index" [checked]="picked().includes(cid(k))" (change)="pick(cid(k), $any($event.target).checked)" />
                <label [for]="'wck-' + $index">{{ k.name }}</label></div>
            }
          </fieldset>
        } @else if (choosable().length === 1) { <p class="ww-hint">{{ singleName() }}</p> }
        <div class="ww-field" [class.is-invalid]="e['due']"><label for="wdue">{{ s.due }} <span class="ww-req">{{ c.opt }}</span></label>
          <input class="ww-input" id="wdue" name="wdue" type="date" [value]="d().dueDate" (input)="set('dueDate', $any($event.target).value)" (change)="set('dueDate', $any($event.target).value)"
            [attr.aria-invalid]="!!e['due']" aria-describedby="wdue-e" />
          @if (e['due']) { <span class="ww-error" id="wdue-e">{{ e['due'] }}</span> }</div>
        @if (canProjects && projectChoices().length) {
          <div class="ww-field"><label for="wprj">{{ projectLabel }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="wprj" name="wprj" (change)="projectId.set($any($event.target).value)">
              <option value="" [selected]="!projectId()">{{ projectNone }}</option>
              @for (p of projectChoices(); track p.id) { <option [value]="p.id" [selected]="p.id === projectId()">{{ p.label }}</option> }
            </select></div>
        }
        <ww-wo-custom-fields [fields]="customFields()" [values]="custom()" [errors]="customErrors()" prefix="wcf" (value)="setCustom($event.id, $event.value)" />
        @if (busy()) { <div role="status" class="ww-loading">{{ c.saving }}</div> }
        <div class="ww-formfoot">
          <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.saveDraft }}</button>
          @if (chosenType()?.approvalRequired) { <button class="ww-btn" type="button" [disabled]="busy()" (click)="save(true)">{{ s.saveSubmit }}</button> }
          <button class="ww-btn" type="button" (click)="cancel()">{{ c.cancel }}</button>
        </div>
      </form>
    }
  `,
})
export class WorkOrderAddPage implements OnInit {
  readonly wo = wo;
  readonly s = wo.add;
  readonly c = wo.common;
  readonly r4 = wo4.add;
  readonly r7 = w7.add;
  readonly formKey = WOM_ADD_FORM;
  /** R7a WOM-07 AC1: Planned or unplanned, no default (null until chosen). */
  readonly planned = signal<boolean | null>(null);
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  readonly canCreate = this.session.can('work_orders.create');
  /** Run 4 Gate 4 cheap gap: create straight into a project (projects.edit; Draft or Active projects at the location's site; the server decides). */
  readonly canProjects = this.session.can('projects.edit');
  readonly projectLabel = PROJECT_LABEL;
  readonly projectNone = PROJECT_NONE;
  readonly projects = signal<ProjectPick[]>([]);
  readonly projectId = signal('');
  readonly projectChoices = computed(() => projectsForCreate(this.projects(), this.locations().find((l) => l.id === this.d().locationId)?.siteId));
  private readonly attempt = new CreateAttempt();

  readonly loading = signal(true);
  readonly loadError = signal<ApiError | null>(null);
  readonly types = signal<AddFormType[]>([]);
  readonly priorities = signal<{ valueId: string; label: string }[]>([]);
  readonly locations = signal<{ id: string; path: string; siteId?: string }[]>([]);
  readonly d = signal<WorkOrderDraft>({ title: '', description: '', typeId: '', priorityId: '', locationId: '', dueDate: '' });
  readonly assets = signal<WoPickedAsset[]>([]);
  readonly errors = signal<Record<string, string>>({});
  readonly summary = signal<string | null>(null);
  readonly failure = signal<string | null>(null);
  /** MOB-08: the create call whose answer never came (or was a 5xx); Retry resends exactly this. */
  readonly pending = signal<PendingCreate | null>(null);
  readonly busy = signal(false);
  /** R2b WOM-40: the custom fields (requiredAt for the chosen type), the entered values and their errors. */
  readonly customFields = signal<LookupCustomField[]>([]);
  readonly custom = signal<CustomDraft>({});
  readonly customErrors = signal<Record<string, string>>({});
  private fieldSeq = 0;
  /** R4a WOM-01 template path: Scratch or Template; the chosen work order template (lookups.workOrderTemplates). */
  readonly source = signal<'scratch' | 'template'>('scratch');
  readonly templates = signal<WorkOrderTemplateView[]>([]);
  readonly templateId = signal('');
  /** R4a WOM-13 (spec 6): the checklists that fit the type and assets; the picker shows when more than one is not automatic. */
  readonly candidates = signal<ChecklistCandidate[]>([]);
  readonly picked = signal<string[]>([]);
  private candidatesSupported = false;
  readonly choosable = computed(() => this.candidates().filter((k) => !k.autoAttach));
  readonly autoNames = computed(() => {
    const names = this.candidates().filter((k) => k.autoAttach).map((k) => k.name);
    return names.length ? fmt(this.r4.auto, { names: names.join(', ') }) : null;
  });
  readonly templateChecklist = computed(() => {
    const t = this.templates().find((x) => x.id === this.templateId());
    return t?.checklistTemplateName ? fmt(this.r4.templateChecklist, { name: t.checklistTemplateName }) : null;
  });
  cid = (k: ChecklistCandidate) => candidateId(k);
  singleName = () => fmt(this.r4.single, { name: this.choosable()[0]?.name ?? '' });

  readonly chosenType = computed(() => this.types().find((t) => t.valueId === this.d().typeId) ?? null);
  readonly safetyType = computed(() =>
    this.chosenType()?.closeoutLevel === 'safety_critical' || this.chosenType()?.code === 'safety_critical' || this.assets().some((a) => a.safetyCritical));
  levelLine = (t: AddFormType) => fmt(this.s.typeLevel, { level: levelText(t.closeoutLevel) });
  removeName = (a: WoPickedAsset) => fmt(this.s.removeAsset, { asset: a.label });

  ngOnInit(): void {
    if (this.canCreate) void this.load();
  }

  /**
   * The form data from GET /work-orders/lookups (active values, the caller's sites). The type settings only add "needs
   * approval" (the second save button); when they cannot be read the form still works with Save as Draft.
   */
  async load(): Promise<void> {
    this.loading.set(true);
    this.loadError.set(null);
    try {
      const [lookups, settings] = await Promise.all([
        this.api.get<WorkOrderLookups>('/work-orders/lookups'),
        this.api.get<WorkOrderTypeView[]>('/work-orders/settings/types').catch(() => [] as WorkOrderTypeView[]),
      ]);
      const approval = new Map(settings.map((t) => [t.valueId, t.approvalRequired]));
      // a type without a closeout level cannot be used yet (the server refuses it)
      this.types.set(lookups.types.filter((t) => !!t.closeoutLevel).map((t) => ({ ...t, approvalRequired: approval.get(t.valueId) ?? false })));
      this.priorities.set([...lookups.priorities].sort((a, b) => a.rank - b.rank).map((p) => ({ valueId: p.valueId, label: p.label })));
      this.locations.set(lookups.locations.map((l) => ({ id: l.id, path: l.path, siteId: l.siteId })));
      if (this.canProjects) this.projects.set(projectPicks(await this.api.get<unknown>('/projects').catch(() => [])));
      this.customFields.set(sortFields(lookups.customFields ?? []));
      const r4 = lookups as WorkOrderLookups & R4aLookups;
      this.templates.set([...(r4.workOrderTemplates ?? [])].sort((a, b) => a.name.localeCompare(b.name)));
      this.candidatesSupported = Array.isArray(r4.checklistCandidates);
      this.setCandidates(r4.checklistCandidates ?? []);
    } catch (x) {
      this.loadError.set(x as ApiError);
    } finally {
      this.loading.set(false);
    }
  }

  /**
   * MOB-25 (Run 3 R7b, F134): a restored draft, or its Discard, sets the radios directly (input on each, change only on the one
   * left checked); the choice follows what is checked, so none checked is no choice (WOM-07 stays required, never a hidden default).
   */
  syncPlanned(): void {
    const on = (id: string) => (document.getElementById(id) as HTMLInputElement | null)?.checked === true;
    this.planned.set(on('wpl-1') ? true : on('wpl-2') ? false : null);
  }

  set(key: keyof WorkOrderDraft, value: string): void {
    this.d.update((d) => ({ ...d, [key]: value }));
    // only when the organization has work order custom fields (or the server offers checklists): the type decides
    if (key === 'typeId' && (this.customFields().length || this.candidatesSupported)) void this.loadTypeFields(value);
  }

  setSource(v: string): void {
    this.source.set(v === 'template' ? 'template' : 'scratch');
    if (v !== 'template') this.templateId.set('');
  }

  /** WOM-01 "Start from template": the template's title, description, type and priority fill the form (still editable). */
  useTemplate(id: string): void {
    this.templateId.set(id);
    const t = this.templates().find((x) => x.id === id);
    if (!t) return;
    const typeId = t.typeId && this.types().some((x) => x.valueId === t.typeId) ? t.typeId : null;
    const priorityId = t.priorityId && this.priorities().some((x) => x.valueId === t.priorityId) ? t.priorityId : null;
    this.d.update((d) => ({
      ...d, title: t.title ?? d.title, description: t.description ?? d.description, typeId: typeId ?? d.typeId, priorityId: priorityId ?? d.priorityId,
    }));
    if (typeId) this.set('typeId', typeId);
  }

  pick(id: string, on: boolean): void {
    this.picked.update((list) => (on ? [...list.filter((x) => x !== id), id] : list.filter((x) => x !== id)));
  }

  private setCandidates(list: ChecklistCandidate[]): void {
    this.candidates.set(list);
    const ids = new Set(list.filter((k) => !k.autoAttach).map(candidateId));
    this.picked.update((p) => p.filter((x) => ids.has(x)));
  }

  setCustom(id: string, value: string): void {
    this.custom.update((c) => ({ ...c, [id]: value }));
  }

  /** The custom fields as the chosen type requires them (GET /work-orders/lookups?typeId=); typed values are kept. */
  private async loadTypeFields(typeId: string): Promise<void> {
    const seq = ++this.fieldSeq;
    try {
      // R4a: the assets are sent too, so the checklist candidates fit both (repeated assetIds keys)
      const assets = this.candidatesSupported ? this.assets().map((a) => `&assetIds=${encodeURIComponent(a.id)}`).join('') : '';
      const l = assets
        ? await this.api.get<WorkOrderLookups & R4aLookups>(`/work-orders/lookups?typeId=${encodeURIComponent(typeId)}${assets}`)
        : await this.api.get<WorkOrderLookups & R4aLookups>('/work-orders/lookups', { typeId: typeId || null });
      if (seq !== this.fieldSeq) return;
      if (this.customFields().length) this.customFields.set(sortFields(l.customFields ?? []));
      if (this.candidatesSupported) this.setCandidates(l.checklistCandidates ?? []);
    } catch {
      // the fields stay as they were; the server checks the requirements on save
    }
  }

  /**
   * Any change of the entries starts a new create attempt (a new client id), so a retry never meets an earlier payload;
   * a kept failed call is dropped with it (Save then sends the changed entries as a new attempt).
   */
  changed(): void {
    this.attempt.reset();
    this.pending.set(null);
  }

  addAsset(a: WoPickedAsset | null): void {
    if (!a || this.assets().some((x) => x.id === a.id)) return;
    this.assets.update((list) => [...list, a]);
    this.changed();
    if (this.candidatesSupported) void this.loadTypeFields(this.d().typeId);
  }

  removeAsset(id: string): void {
    this.assets.update((list) => list.filter((a) => a.id !== id));
    this.changed();
    if (this.candidatesSupported) void this.loadTypeFields(this.d().typeId);
  }

  async save(submitAfter: boolean): Promise<void> {
    if (this.busy()) return;
    this.failure.set(null);
    const d = this.d();
    const errs = validateWorkOrder(d);
    if (this.source() === 'template' && !this.templateId()) errs['template'] = this.r4.templateRequired;
    const plannedErr = plannedError(this.planned());
    if (plannedErr) errs['planned'] = plannedErr;
    if (this.showErrors(errs, validateCustom(this.customFields(), this.custom(), 'create'))) return;
    const id = this.attempt.current();
    await this.send({
      body: {
        id, title: d.title.trim(), description: orNull(d.description), typeId: d.typeId, priorityId: d.priorityId, locationId: d.locationId,
        assetIds: this.assets().map((a) => a.id), dueDate: d.dueDate || null, customValues: customValuesOf(this.customFields(), this.custom()),
        plannedWork: this.planned(),
        // R4a: the template path (WOM-01) and the checklists chosen in the picker (spec 6); the server adds the automatic ones
        ...(this.source() === 'template' && this.templateId() ? { workOrderTemplateId: this.templateId() } : {}),
        ...(this.picked().length ? { checklistTemplateIds: this.picked() } : {}),
        // Gate 4 cheap gap: only a project still offered for the chosen location's site is sent
        ...(this.projectId() && this.projectChoices().some((p) => p.id === this.projectId()) ? { projectId: this.projectId() } : {}),
      },
      headers: this.attempt.headers(),
      submitAfter,
    });
  }

  /** MOB-08 Retry: the same body (same id) and the same X-Client-Operation-Id as the call whose answer was lost. */
  async retry(): Promise<void> {
    const call = this.pending();
    if (!call || this.busy()) return;
    await this.send(call);
  }

  private async send(call: PendingCreate): Promise<void> {
    this.busy.set(true);
    try {
      const res = await this.api.postWithHeaders<WorkOrderView>('/work-orders', call.body, call.headers);
      const view = res.body;
      // a replay answers the order the lost call created (spec 2.5): it opens; nothing new was added
      const replayed = (res.header(REPLAYED_HEADER) ?? '').toLowerCase() === 'true';
      this.attempt.reset();
      this.pending.set(null);
      let message = fmt(replayed ? this.s.alreadySaved : this.s.saved, { number: view.number });
      if (call.submitAfter && view.allowedTransitions.includes('submit')) {
        try {
          await this.api.post<WorkOrderView>(`/work-orders/${view.id}/transitions`, { transition: 'submit', rowVersion: view.rowVersion });
          message = fmt(this.s.submitted, { number: view.number });
        } catch (x) {
          message = fmt(this.s.notSubmitted, { number: view.number, why: problemDetail(x) });
        }
      }
      this.saved.saved(message);
      this.dirty.clear(this.formKey);
      await this.router.navigate(['/work-orders', view.id]);
    } catch (x) {
      this.fail(x, call);
    } finally {
      this.busy.set(false);
    }
  }

  private fail(x: unknown, call: PendingCreate): void {
    if (!(x instanceof ApiError)) throw x;
    if (isRetryableFailure(x)) {
      // no answer, or the server failed: the order may exist. The exact call is kept so Retry can never add a second one.
      this.pending.set(call);
      setTimeout(() => document.getElementById('fail-h')?.focus());
      return;
    }
    this.pending.set(null);
    const code = problemCode(x);
    if (code === 'client_id_conflict' || code === 'invalid_id') this.attempt.reset(); // the next save is a new attempt
    const customErrs = customErrorsOf(this.customFields(), x.fieldErrors(), problemField<unknown>(x, 'missing'));
    if (Object.keys(customErrs).length && this.showErrors({}, customErrs)) return;
    const errs: Record<string, string> = {};
    for (const [k, msg] of Object.entries(x.fieldErrors())) errs[FIELD_OF[k] ?? k] = msg;
    const known = Object.keys(errs).filter((k) => Object.values(FIELD_OF).includes(k));
    if (known.length && this.showErrors(Object.fromEntries(known.map((k) => [k, errs[k]])))) return;
    this.failure.set(problemDetail(x) || this.c.notSavedBody);
    setTimeout(() => document.getElementById('fail-h')?.focus());
  }

  private showErrors(errs: Record<string, string>, customErrs: Record<string, string> = {}): boolean {
    this.errors.set(errs);
    this.customErrors.set(customErrs);
    const n = Object.keys(errs).length + Object.keys(customErrs).length;
    this.summary.set(n === 0 ? null : n === 1 ? this.c.fixField : fmt(this.c.fixFields, { count: n }));
    if (n) setTimeout(() => document.getElementById('sum-h')?.focus());
    return n > 0;
  }

  /** Cancel discards the entries, so nothing is left unsaved and the leave prompt never fires. */
  cancel(): void {
    this.dirty.clear(this.formKey);
    void this.router.navigate(['/work-orders']);
  }
}

function sortFields(list: LookupCustomField[]): LookupCustomField[] {
  return [...list].sort((a, b) => (a.sortOrder ?? 0) - (b.sortOrder ?? 0) || a.label.localeCompare(b.label));
}
