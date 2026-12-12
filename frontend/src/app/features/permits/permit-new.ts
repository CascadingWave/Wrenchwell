import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { prm } from '../../core/strings/prm';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { AssetPicker, PickedAsset } from '../assets/picker';
import { itemsOf, keepsOperation, messageOf, operationId, refusal } from '../pack-records/pack-models';
import { Person, readPeople } from '../safety/safety-models';
import { PermitFields } from './permit-fields';
import { PermitNav } from './permit-nav';
import { PermitDetail, PermitField, PermitTemplateRow, PermitVersionRow, fieldValueErrors, permitSite, wireValue, zoneOf } from './permit-models';

const FORM = 'prm-new';
type Mode = 'template' | 'group';
type Kind = 'asset' | 'location';
interface LocationRow { id: string; name: string; path?: string | null }

/**
 * Run 12 R2d (SAF-01, SAF-47, SAF-48 AC1, SAF-50; S17 h j; spec R2 section 6): scr-prm-new (/permits/new, work_orders.view; the server checks
 * execute or edit at the subject's site). A permit on an asset or a location without a work order: from a permit (its newest published
 * version: its fields, a draft saving with gaps) or from a permit group (the asset's flag picks the permit, S17j); the subject; the permit
 * number; the duration in whole minutes with the template's maximum shown (required when the version says so). Save draft posts POST
 * /permits with a client record id and opens the new permit. A 422 permit_mode_selected_by_asset shows the screen's own sentence (R2e, D-R2-2) under the permit
 * and offers the group; every other refused field shows under its own input; the entries are kept.
 */
@Component({
  selector: 'ww-permit-new',
  imports: [RouterLink, AssetPicker, PermitFields, PermitNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/permits">{{ c.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-permit-nav />
    @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.failed }}</h2>&ngsp;<p>{{ f }}</p></div></div> }
    <form [attr.data-ww-form]="formKey" class="ww-form" (submit)="$event.preventDefault(); save()" novalidate>
      <fieldset class="ww-fieldset"><legend>{{ s.from }}</legend>
        <div class="ww-check"><input type="radio" id="pn-mode-t" name="mode" value="template" [checked]="mode() === 'template'" (change)="mode.set('template')" /><label for="pn-mode-t">{{ s.fromTemplate }}</label></div>
        <div class="ww-check"><input type="radio" id="pn-mode-g" name="mode" value="group" [checked]="mode() === 'group'" (change)="mode.set('group')" /><label for="pn-mode-g">{{ s.fromGroup }}</label></div>
      </fieldset>
      @if (mode() === 'template') {
        <div class="ww-field" [class.is-invalid]="!!err()['template']"><label for="pn-template">{{ c.template }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="pn-template" name="permitTemplateId" [attr.aria-invalid]="err()['template'] ? 'true' : 'false'" [attr.aria-describedby]="err()['template'] ? 'pn-template-e' : null"
            (change)="choose($any($event.target).value)">
            <option value="" [selected]="!templateId()">{{ c.choose }}</option>
            @for (t of templates(); track t.id) { <option [value]="t.id" [selected]="templateId() === t.id">{{ t.name }}</option> }
          </select>
          @if (err()['template']) { <span class="ww-error" id="pn-template-e">{{ err()['template'] }}</span> }
          @if (suggestedGroup(); as g) { <div class="ww-actions"><button type="button" class="ww-btn ww-btn-sm" (click)="useGroup(g)">{{ useGroupLabel(g) }}</button></div> }</div>
      } @else {
        <div class="ww-field" [class.is-invalid]="!!err()['group']"><label for="pn-group">{{ s.group }} <span class="ww-req">{{ c.req }}</span></label>
          <input class="ww-input" id="pn-group" name="templateGroup" maxlength="100" [value]="group()" aria-describedby="pn-group-h" [attr.aria-invalid]="err()['group'] ? 'true' : 'false'"
            (input)="group.set($any($event.target).value)" /><span class="ww-hint" id="pn-group-h">{{ s.groupHint }}</span>
          @if (err()['group']) { <span class="ww-error" id="pn-group-e">{{ err()['group'] }}</span> }</div>
      }
      <fieldset class="ww-fieldset"><legend>{{ s.subjectKind }}</legend>
        <div class="ww-check"><input type="radio" id="pn-kind-a" name="subjectKind" value="asset" [checked]="kind() === 'asset'" (change)="kind.set('asset')" /><label for="pn-kind-a">{{ s.asset }}</label></div>
        <div class="ww-check"><input type="radio" id="pn-kind-l" name="subjectKind" value="location" [checked]="kind() === 'location'" (change)="kind.set('location')" /><label for="pn-kind-l">{{ s.location }}</label></div>
      </fieldset>
      @if (kind() === 'asset') {
        <ww-asset-picker idPrefix="pn-asset" [label]="s.asset" [required]="true" [selected]="asset()" [error]="err()['subject']" (picked)="asset.set($event)" />
      } @else {
        <div class="ww-field" [class.is-invalid]="!!err()['subject']"><label for="pn-loc-q">{{ s.location }} <span class="ww-req">{{ c.req }}</span></label>
          <input class="ww-input" type="search" id="pn-loc-q" [value]="locQuery()" (input)="locQuery.set($any($event.target).value)" (keydown.enter)="$event.preventDefault(); findLocations()" />
          <label class="ww-sr" for="pn-loc">{{ s.locationId }}</label>
          <select class="ww-select" id="pn-loc" name="locationId" [attr.aria-invalid]="err()['subject'] ? 'true' : 'false'" [attr.aria-describedby]="err()['subject'] ? 'pn-loc-e' : null" (change)="locationId.set($any($event.target).value)">
            <option value="" [selected]="!locationId()">{{ c.choose }}</option>
            @for (l of locations(); track l.id) { <option [value]="l.id" [selected]="locationId() === l.id">{{ l.path || l.name }}</option> }
          </select>
          @if (err()['subject']) { <span class="ww-error" id="pn-loc-e">{{ err()['subject'] }}</span> }</div>
      }
      <div class="ww-field" [class.is-invalid]="!!err()['number']"><label for="pn-number">{{ s.number }} <span class="ww-req">{{ c.opt }}</span></label>
        <input class="ww-input" id="pn-number" name="permitNumber" maxlength="100" [value]="number()" [attr.aria-invalid]="err()['number'] ? 'true' : 'false'" (input)="number.set($any($event.target).value)" />
        @if (err()['number']) { <span class="ww-error">{{ err()['number'] }}</span> }</div>
      <div class="ww-field" [class.is-invalid]="!!err()['duration']"><label for="pn-duration">{{ s.duration }} <span class="ww-req">{{ durationRequired() ? c.req : c.opt }}</span></label>
        <input class="ww-input" id="pn-duration" name="requestedDurationMinutes" type="number" min="1" step="1" [attr.max]="max()" [value]="duration()"
          [attr.aria-describedby]="max() ? 'pn-duration-h' + (err()['duration'] ? ' pn-duration-e' : '') : (err()['duration'] ? 'pn-duration-e' : null)" [attr.aria-invalid]="err()['duration'] ? 'true' : 'false'"
          (input)="duration.set($any($event.target).value)" />
        @if (max(); as m) { <span class="ww-hint" id="pn-duration-h" data-testid="prm-duration-max">{{ maxLine(m) }}</span> }
        @if (err()['duration']) { <span class="ww-error" id="pn-duration-e">{{ err()['duration'] }}</span> }</div>
      @if (mode() === 'template' && fields().length) {
        <ww-permit-fields prefix="pn-f-" [fields]="fields()" [values]="values()" [errors]="fieldErr()" [people]="people()" (changed)="setValue($event)" />
      }
      <div class="ww-formfoot"><a class="ww-btn" routerLink="/permits">{{ c.cancel }}</a>
        <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? c.saving : s.save }}</button></div>
    </form>
  `,
})
export class PermitNewPage implements OnInit {
  readonly s = prm.create;
  readonly c = prm.common;
  readonly formKey = FORM;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private recordId = operationId();

  readonly mode = signal<Mode>('template');
  readonly kind = signal<Kind>('asset');
  readonly templates = signal<PermitTemplateRow[]>([]);
  readonly templateId = signal('');
  readonly version = signal<PermitVersionRow | null>(null);
  readonly group = signal('');
  readonly suggestedGroup = signal<string | null>(null);
  readonly asset = signal<PickedAsset | null>(null);
  readonly locQuery = signal('');
  readonly locations = signal<LocationRow[]>([]);
  readonly locationId = signal('');
  readonly number = signal('');
  readonly duration = signal('');
  readonly values = signal<Record<string, string>>({});
  readonly err = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly people = signal<Person[]>([]);

  readonly fields = computed<PermitField[]>(() => (this.version()?.fieldsSchema ?? []).filter((f) => !!f?.key && !f.postSign));
  readonly max = computed(() => (this.mode() === 'template' ? (this.version()?.maxDurationMinutes ?? null) : null));
  readonly durationRequired = computed(() => this.mode() === 'template' && !!this.version()?.durationRequired);
  readonly fieldErr = computed(() => {
    const out: Record<string, string> = {};
    for (const [k, v] of Object.entries(this.err())) if (k.startsWith('f.')) out[k.slice(2)] = v;
    return out;
  });
  maxLine = (m: number) => fmt(this.s.durationHint, { max: m });
  useGroupLabel = (g: string) => fmt(this.s.useGroup, { group: g });
  setValue = (e: { key: string; value: string }) => this.values.set({ ...this.values(), [e.key]: e.value });

  ngOnInit(): void {
    this.api.get<unknown>('/checklists/permit-templates').then((b) => this.templates.set(itemsOf<PermitTemplateRow>(b).filter((t) => t.active !== false))).catch(() => undefined);
    void readPeople(this.api).then((p) => this.people.set(p));
  }

  /** The chosen permit and its newest published version (fields, maximum duration); a permit without one says so. */
  async choose(id: string): Promise<void> {
    this.templateId.set(id);
    this.version.set(null);
    this.values.set({});
    this.suggestedGroup.set(null);
    const e = { ...this.err() };
    delete e['template'];
    for (const k of Object.keys(e)) if (k.startsWith('f.')) delete e[k];
    this.err.set(e);
    if (!id) return;
    try {
      const t = await this.api.get<{ versions?: PermitVersionRow[] }>(`/checklists/permit-templates/${id}`);
      if (this.templateId() !== id) return;
      const v = (t.versions ?? []).filter((x) => x.state === 'published').sort((a, b) => b.versionNo - a.versionNo)[0] ?? null;
      this.version.set(v);
      if (!v) this.err.set({ ...this.err(), template: this.s.noVersion });
    } catch (x) {
      if (this.templateId() === id) this.err.set({ ...this.err(), template: messageOf(x, this.s.noVersion) });
    }
  }

  useGroup(g: string): void {
    this.mode.set('group');
    this.group.set(g);
    this.suggestedGroup.set(null);
    this.err.set({});
    this.failure.set(null);
  }

  async findLocations(): Promise<void> {
    const q = this.locQuery().trim();
    if (!q) return;
    try {
      this.locations.set(itemsOf<LocationRow>(await this.api.get<unknown>('/locations', { q, pageSize: 100 })));
    } catch {
      this.locations.set([]);
    }
  }

  async save(): Promise<void> {
    if (this.busy()) return;
    const e: Record<string, string> = {};
    const v = this.version();
    if (this.mode() === 'template' && !this.templateId()) e['template'] = this.s.templateRequired;
    else if (this.mode() === 'template' && !v) e['template'] = this.s.noVersion;
    if (this.mode() === 'group' && !this.group().trim()) e['group'] = this.s.groupRequired;
    const subjectId = this.kind() === 'asset' ? (this.asset()?.id ?? '') : this.locationId();
    if (!subjectId) e['subject'] = this.s.subjectRequired;
    const raw = this.duration().trim();
    const minutes = raw ? Number(raw) : null;
    const max = this.max();
    if (minutes === null && this.durationRequired()) e['duration'] = this.s.durationNeeded;
    else if (minutes !== null && (!Number.isInteger(minutes) || minutes < 1 || (max !== null && minutes > max))) e['duration'] = fmt(this.s.durationRange, { max: max ?? '' });
    this.err.set(e);
    if (Object.keys(e).length) return;
    const zone = zoneOf(this.session, permitSite(this.session));
    const fieldValues: Record<string, unknown> = {};
    if (this.mode() === 'template') {
      for (const f of this.fields()) {
        const w = wireValue(f, this.values()[f.key] ?? '', zone);
        if (w !== null) fieldValues[f.key] = w;
      }
    }
    const body: Record<string, unknown> = {
      // Run 12 RF (r2 item 1): the API's subject kind of a location is location_node (R5Values.SubjectLocation)
      id: this.recordId, subjectKind: this.kind() === 'location' ? 'location_node' : 'asset', subjectId, permitNumber: this.number().trim() || null, fieldValues,
      permitTemplateVersionId: this.mode() === 'template' ? v!.id : null, templateGroup: this.mode() === 'group' ? this.group().trim() : null,
      requestedDurationMinutes: minutes,
    };
    this.busy.set(true);
    this.failure.set(null);
    this.suggestedGroup.set(null);
    try {
      const made = await this.api.post<PermitDetail>('/permits', body);
      this.dirty.clear(FORM);
      this.toast.show(this.s.created);
      await this.router.navigate(['/permits', made?.id ?? this.recordId]);
    } catch (x) {
      // a definite refusal created nothing: the next attempt is a new record id; a lost answer keeps it (the server replays the one record)
      if (!keepsOperation(x)) this.recordId = operationId();
      this.err.set(this.refused(x));
      // Run 12 R2e (D-R2-2): the mode refusal shows the screen's own sentence in the banner too (the server detail is not shown)
      const mode = refusal(x).code === 'permit_mode_selected_by_asset';
      this.failure.set(keepsOperation(x) ? this.c.notSaved : mode ? this.s.modeByAsset : messageOf(x, this.s.failed));
    } finally {
      this.busy.set(false);
    }
  }

  private refused(x: unknown): Record<string, string> {
    const out: Record<string, string> = {};
    for (const [k, v] of Object.entries(fieldValueErrors(x))) out['f.' + k] = v;
    const r = refusal(x);
    if (r.code === 'permit_mode_selected_by_asset') {
      out['template'] = this.s.modeByAsset; // Run 12 R2e (D-R2-2): the screen's own sentence, never the server text (no API field name)
      const g = ((x as ApiError).body as { templateGroup?: unknown } | null)?.templateGroup;
      if (typeof g === 'string' && g) this.suggestedGroup.set(g);
    }
    if (r.code === 'permit_duration_exceeds_template') out['duration'] = r.detail ?? this.s.durationRange;
    if (x instanceof ApiError) {
      const fe = x.fieldErrors();
      const map: Record<string, string> = {
        permitTemplateVersionId: 'template', templateGroup: 'group', subjectId: 'subject', subjectKind: 'subject', requestedDurationMinutes: 'duration', permitNumber: 'number',
      };
      for (const [k, key] of Object.entries(map)) if (fe[k] && !out[key]) out[key] = fe[k];
    }
    return out;
  }
}
