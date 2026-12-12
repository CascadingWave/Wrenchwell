import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { StatusBadge } from '../../shell/table/status-badge';
import { whenIn } from '../records/common';
import { sentence } from '../identity/r4-models';

export interface PermitFieldDef { key: string; label: string; type: string; required: boolean; choices?: string[] | null }
export interface PermitSlotDef { slotNo: number; meaning: string; signerRole: string | null; required: boolean }

export interface PermitTemplateVersion {
  id: string;
  versionNo: number;
  state: string;
  hardStop?: boolean | null;
  fieldsSchema?: PermitFieldDef[];
  signerSlots?: PermitSlotDef[];
  maxDurationMinutes: number;
  minWaitMinutes: number | null;
  earlyClose: string | null;
  cancelRequiresSignature?: boolean;
  reminderLeadMinutes?: number[];
  retentionMonths?: number | null;
  publishedAt?: string | null;
  retiredAt?: string | null;
  rowVersion: number;
}

export interface PermitTemplateDetail {
  id: string;
  name: string;
  legallyRequired: boolean;
  validityHours: number | null;
  requiresNumber: boolean;
  active: boolean;
  retiredAt?: string | null;
  rowVersion: number;
  versions: PermitTemplateVersion[];
}

interface SlotDraft { meaning: string; signerRole: string; required: boolean }

export interface VersionDraft {
  maxDuration: string;
  leads: string;
  minWait: string;
  earlyClose: string;
  cancelSigned: boolean;
  retention: string;
  slots: SlotDraft[];
}

export const PERMIT_VERSION_FORM = 'permit-template-version';

const T = {
  crumb: 'Checklist templates', what: 'permit template', loading: 'Loading the permit template...', dash: '-', tabs: 'Permit template sections',
  details: 'Details', versions: 'Versions', legal: 'Legally required', hardStop: 'Yes: a hard stop with no override at start', internal: 'No: warns and asks for a reason',
  validity: 'Validity', hours: '{n} hours', number: 'Requires a permit number', yes: 'Yes', no: 'No', status: 'Status', active: 'Active', retired: 'Retired',
  caption: 'Versions of the permit template', version: 'Version', state: 'State', maxCol: 'Maximum duration', minCol: 'Minimum wait', earlyCol: 'Early close',
  leadsCol: 'Reminders', slotsCol: 'Signer slots', publishedCol: 'Published', minutes: '{n} minutes', none: 'No versions yet.',
  noneBody: 'A permit is issued from a published version. Create the first version, then publish it.', newVersion: 'New version', needsAdmin: 'Changing versions needs checklists administration.',
  edit: 'Edit', publish: 'Publish', editName: 'Edit version {n}', publishName: 'Publish version {n}', frozen: 'Published and retired versions are frozen; create a new version to change them.',
  newTitle: 'New version', editTitle: 'Edit version {n}', formLabel: 'Permit template version', maxDuration: 'Maximum duration (minutes)', leads: 'Reminder lead times (minutes)',
  leadsHint: 'Comma separated, for example 240, 60: reminders before the permit expires.', minWait: 'Minimum wait (minutes)', minWaitHint: 'The earliest a permit may close after it is issued.',
  earlyClose: 'Early close', earlyNone: 'No rule', earlyBlock: 'Block closing before the minimum wait', earlyReason: 'Allow with a reason',
  cancelSigned: 'Cancelling needs a signature', retention: 'Retention (months)', slots: 'Signer slots', slotN: 'Slot {n}', meaning: 'Slot {n} meaning', role: 'Slot {n} signer role',
  slotRequired: 'Slot {n} required to activate', addSlot: 'Add signer slot', removeSlot: 'Remove slot {n}', noSlots: 'No signer slots: a permit of this version is current when issued.',
  save: 'Save draft', cancel: 'Cancel', saving: 'Saving...', req: 'Required', opt: 'Optional', notSaved: 'Not saved', failed: 'The change was not saved. Try again.',
  maxBad: 'Give the maximum duration in whole minutes above 0.', leadsBad: 'Use whole minutes above 0, separated by commas.', minWaitBad: 'Use whole minutes, 0 or more.',
  retentionBad: 'Use whole months above 0.', meaningRequired: 'Give the meaning of each signer slot.', saved: 'Version {n} saved as a draft.', created: 'New draft version saved.',
  published: 'Version {n} published.',
  states: { draft: 'Draft', published: 'Published', retired: 'Retired' } as Record<string, string>,
};

const whole = (s: string) => /^\d+$/.test(s.trim());

/** Comma list of whole minutes; null when one item is not a whole number above 0. */
export function leadList(raw: string): number[] | null {
  const parts = raw.split(',').map((p) => p.trim()).filter((p) => p !== '');
  if (parts.some((p) => !whole(p) || Number(p) <= 0)) return null;
  return parts.map(Number);
}

export function versionDraft(v: PermitTemplateVersion | null): VersionDraft {
  return {
    maxDuration: v ? String(v.maxDurationMinutes) : '', leads: (v?.reminderLeadMinutes ?? []).join(', '), minWait: v?.minWaitMinutes === null || v?.minWaitMinutes === undefined ? '' : String(v.minWaitMinutes),
    earlyClose: v?.earlyClose ?? '', cancelSigned: !!v?.cancelRequiresSignature, retention: v?.retentionMonths ? String(v.retentionMonths) : '',
    slots: (v?.signerSlots ?? []).map((s) => ({ meaning: s.meaning ?? '', signerRole: s.signerRole ?? '', required: !!s.required })),
  };
}

export function validateVersion(d: VersionDraft): Record<string, string> {
  const e: Record<string, string> = {};
  if (!(whole(d.maxDuration) && Number(d.maxDuration.trim()) > 0)) e['max'] = T.maxBad;
  if (leadList(d.leads) === null) e['leads'] = T.leadsBad;
  if (d.minWait.trim() && !whole(d.minWait)) e['minWait'] = T.minWaitBad;
  if (d.retention.trim() && !(whole(d.retention) && Number(d.retention.trim()) > 0)) e['retention'] = T.retentionBad;
  if (d.slots.some((s) => !s.meaning.trim())) e['slots'] = T.meaningRequired;
  return e;
}

export function versionBody(d: VersionDraft, fieldsSchema: PermitFieldDef[], rowVersion: number | null): Record<string, unknown> {
  return {
    fieldsSchema, signerSlots: d.slots.map((s, i) => ({ slotNo: i + 1, meaning: s.meaning.trim(), signerRole: s.signerRole.trim() || null, required: s.required })),
    maxDurationMinutes: Number(d.maxDuration.trim()), minWaitMinutes: d.minWait.trim() ? Number(d.minWait.trim()) : null, earlyClose: d.earlyClose || null,
    cancelRequiresSignature: d.cancelSigned, reminderLeadMinutes: leadList(d.leads) ?? [], retentionMonths: d.retention.trim() ? Number(d.retention.trim()) : null,
    ...(rowVersion !== null ? { rowVersion } : {}),
  };
}

const n = (t: string, v: number | string) => t.replace('{n}', String(v));

/**
 * Run 9 R5 (PEN-34-AC3; D15): scr-chk-permit-template (/checklists/permit-templates/:id, checklists.view). The template's details and a
 * Versions tab, one row per version with its state and limits. With checklists.administer: "New version" (a draft, form
 * permit-template-version), "Edit" and "Publish" of a draft. A published or retired version offers no Edit (frozen; the server refuses with
 * permit_template_version_frozen and that sentence is shown). The legally-required flag is the template's (edited on the Permits tab).
 */
@Component({
  selector: 'ww-chk-permit-template-detail',
  imports: [RouterLink, StateBanner, StatusBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0} td{overflow-wrap:anywhere} .ww-slot{display:flex;flex-wrap:wrap;gap:8px;align-items:flex-end;margin-bottom:8px}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/checklists/templates">{{ t.crumb }}</a></li><li aria-current="page">{{ tpl()?.name ?? t.what }}</li></ol></nav>
    <ww-state [error]="error()" [what]="t.what" (retry)="load()" />
    @if (tpl(); as p) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ p.name }}</h1>
        <p class="ww-sub"><ww-status-badge [label]="p.active ? t.active : t.retired" [tone]="p.active ? 'success' : 'neutral'" /></p></div></div>
      <div class="ww-tabs" role="tablist" [attr.aria-label]="t.tabs">
        <button type="button" role="tab" id="pt-tab-d" [attr.aria-selected]="tab() === 'details'" aria-controls="pt-panel-d" (click)="tab.set('details')">{{ t.details }}</button>
        <button type="button" role="tab" id="pt-tab-v" [attr.aria-selected]="tab() === 'versions'" aria-controls="pt-panel-v" (click)="tab.set('versions')">{{ t.versions }}</button>
      </div>
      @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ t.notSaved }}</h2><p>{{ f }}</p></div></div> }
      @if (tab() === 'details') {
        <div class="ww-card" role="tabpanel" id="pt-panel-d" aria-labelledby="pt-tab-d">
          <dl class="ww-kv"><dt>{{ t.legal }}</dt><dd>{{ p.legallyRequired ? t.hardStop : t.internal }}</dd>
            <dt>{{ t.validity }}</dt><dd>{{ p.validityHours ? hours(p.validityHours) : t.dash }}</dd>
            <dt>{{ t.number }}</dt><dd>{{ p.requiresNumber ? t.yes : t.no }}</dd>
            <dt>{{ t.status }}</dt><dd>{{ p.active ? t.active : t.retired }}</dd></dl>
        </div>
      } @else {
        <div class="ww-card" role="tabpanel" id="pt-panel-v" aria-labelledby="pt-tab-v">
          <div class="ww-actions">
            @if (canAdmin) { <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="openNew()">{{ t.newVersion }}</button> }
            @else { <button type="button" class="ww-btn" disabled aria-describedby="ptv-why">{{ t.newVersion }}</button><span class="ww-hint" id="ptv-why">{{ t.needsAdmin }}</span> }
          </div>
          @if (sorted().length) {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ t.caption }}</caption>
              <thead><tr><th scope="col">{{ t.version }}</th><th scope="col">{{ t.state }}</th><th scope="col">{{ t.maxCol }}</th><th scope="col">{{ t.minCol }}</th>
                <th scope="col">{{ t.earlyCol }}</th><th scope="col">{{ t.leadsCol }}</th><th scope="col">{{ t.slotsCol }}</th><th scope="col">{{ t.publishedCol }}</th><th scope="col"><span class="ww-sr">{{ t.edit }}</span></th></tr></thead>
              <tbody>@for (v of sorted(); track v.id) {
                <tr><td>{{ t.version }} {{ v.versionNo }}</td><td><ww-status-badge [label]="stateText(v.state)" [tone]="v.state === 'published' ? 'success' : v.state === 'draft' ? 'info' : 'neutral'" /></td>
                  <td>{{ mins(v.maxDurationMinutes) }}</td><td>{{ v.minWaitMinutes === null ? t.dash : mins(v.minWaitMinutes) }}</td><td>{{ early(v.earlyClose) }}</td>
                  <td>{{ (v.reminderLeadMinutes ?? []).length ? (v.reminderLeadMinutes ?? []).join(', ') : t.dash }}</td><td class="ww-num">{{ (v.signerSlots ?? []).length }}</td>
                  <td>{{ when(v.publishedAt) }}</td>
                  <td>@if (canAdmin && v.state === 'draft') {
                    <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" [attr.aria-label]="nm(t.editName, v.versionNo)" (click)="openEdit(v)">{{ t.edit }}</button>
                    <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" [attr.aria-label]="nm(t.publishName, v.versionNo)" (click)="publish(v)">{{ t.publish }}</button>
                  }</td></tr>
              }</tbody></table></div>
            <p class="ww-hint">{{ t.frozen }}</p>
          } @else { <div class="ww-empty"><h2>{{ t.none }}</h2><p>{{ t.noneBody }}</p></div> }

          @if (editing(); as ed) {
            @let e = errors();
            <form class="ww-form" [attr.data-ww-form]="formKey" [attr.aria-label]="t.formLabel" (submit)="$event.preventDefault(); save()" novalidate>
              <h3>{{ ed.id ? nm(t.editTitle, ed.versionNo ?? '') : t.newTitle }}</h3>
              <div class="ww-grid2">
                <div class="ww-field" [class.is-invalid]="!!e['max']"><label for="ptv-max">{{ t.maxDuration }} <span class="ww-req">{{ t.req }}</span></label>
                  <input class="ww-input" id="ptv-max" name="ptv-max" type="text" inputmode="numeric" maxlength="6" [value]="d().maxDuration" (input)="set('maxDuration', $any($event.target).value)" [attr.aria-invalid]="!!e['max']" aria-describedby="ptv-max-e" />
                  @if (e['max']) { <span class="ww-error" id="ptv-max-e">{{ e['max'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="!!e['leads']"><label for="ptv-leads">{{ t.leads }} <span class="ww-req">{{ t.opt }}</span></label>
                  <input class="ww-input" id="ptv-leads" name="ptv-leads" type="text" maxlength="100" [value]="d().leads" (input)="set('leads', $any($event.target).value)" [attr.aria-invalid]="!!e['leads']" aria-describedby="ptv-leads-h ptv-leads-e" />
                  <span class="ww-hint" id="ptv-leads-h">{{ t.leadsHint }}</span>
                  @if (e['leads']) { <span class="ww-error" id="ptv-leads-e">{{ e['leads'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="!!e['minWait']"><label for="ptv-min">{{ t.minWait }} <span class="ww-req">{{ t.opt }}</span></label>
                  <input class="ww-input" id="ptv-min" name="ptv-min" type="text" inputmode="numeric" maxlength="6" [value]="d().minWait" (input)="set('minWait', $any($event.target).value)" [attr.aria-invalid]="!!e['minWait']" aria-describedby="ptv-min-h ptv-min-e" />
                  <span class="ww-hint" id="ptv-min-h">{{ t.minWaitHint }}</span>
                  @if (e['minWait']) { <span class="ww-error" id="ptv-min-e">{{ e['minWait'] }}</span> }</div>
                <div class="ww-field"><label for="ptv-early">{{ t.earlyClose }} <span class="ww-req">{{ t.opt }}</span></label>
                  <select class="ww-select" id="ptv-early" name="ptv-early" [value]="d().earlyClose" (change)="set('earlyClose', $any($event.target).value)">
                    <option value="">{{ t.earlyNone }}</option><option value="block">{{ t.earlyBlock }}</option><option value="reason">{{ t.earlyReason }}</option>
                  </select></div>
                <div class="ww-field" [class.is-invalid]="!!e['retention']"><label for="ptv-ret">{{ t.retention }} <span class="ww-req">{{ t.opt }}</span></label>
                  <input class="ww-input" id="ptv-ret" name="ptv-ret" type="text" inputmode="numeric" maxlength="4" [value]="d().retention" (input)="set('retention', $any($event.target).value)" [attr.aria-invalid]="!!e['retention']" aria-describedby="ptv-ret-e" />
                  @if (e['retention']) { <span class="ww-error" id="ptv-ret-e">{{ e['retention'] }}</span> }</div>
                <div class="ww-field"><div class="ww-check"><input type="checkbox" id="ptv-cs" name="ptv-cs" [checked]="d().cancelSigned" (change)="flag($any($event.target).checked)" /><label for="ptv-cs">{{ t.cancelSigned }}</label></div></div>
              </div>
              <fieldset class="ww-fieldset" [class.is-invalid]="!!e['slots']"><legend>{{ t.slots }}</legend>
                @for (s of d().slots; track $index; let i = $index) {
                  <div class="ww-slot">
                    <div class="ww-field"><label [for]="'ptv-sm-' + i">{{ nm(t.meaning, i + 1) }}</label>
                      <input class="ww-input" [id]="'ptv-sm-' + i" [name]="'ptv-sm-' + i" type="text" maxlength="100" [value]="s.meaning" (input)="slot(i, 'meaning', $any($event.target).value)" /></div>
                    <div class="ww-field"><label [for]="'ptv-sr-' + i">{{ nm(t.role, i + 1) }}</label>
                      <input class="ww-input" [id]="'ptv-sr-' + i" [name]="'ptv-sr-' + i" type="text" maxlength="100" [value]="s.signerRole" (input)="slot(i, 'signerRole', $any($event.target).value)" /></div>
                    <div class="ww-check"><input type="checkbox" [id]="'ptv-sq-' + i" [name]="'ptv-sq-' + i" [checked]="s.required" (change)="slot(i, 'required', $any($event.target).checked)" /><label [for]="'ptv-sq-' + i">{{ nm(t.slotRequired, i + 1) }}</label></div>
                    <button type="button" class="ww-btn ww-btn-sm" (click)="removeSlot(i)">{{ nm(t.removeSlot, i + 1) }}</button>
                  </div>
                } @empty { <p class="ww-hint">{{ t.noSlots }}</p> }
                @if (e['slots']) { <span class="ww-error">{{ e['slots'] }}</span> }
                <button type="button" class="ww-btn ww-btn-sm" (click)="addSlot()">{{ t.addSlot }}</button>
              </fieldset>
              @if (busy()) { <div role="status" class="ww-loading">{{ t.saving }}</div> }
              <div class="ww-formfoot">
                <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ t.save }}</button>
                <button class="ww-btn" type="button" (click)="close()">{{ t.cancel }}</button>
              </div>
            </form>
          }
        </div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ t.loading }}</div> }
  `,
})
export class PermitTemplateDetailPage implements OnInit {
  readonly t = T;
  readonly formKey = PERMIT_VERSION_FORM;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly route = inject(ActivatedRoute);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  private readonly zone = this.session.me()?.organization?.defaultTimeZone ?? 'UTC';
  readonly canAdmin = this.session.can('checklists.administer');
  readonly tpl = signal<PermitTemplateDetail | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly tab = signal<'details' | 'versions'>('details');
  readonly editing = signal<{ id: string | null; versionNo: number | null; rowVersion: number | null; fieldsSchema: PermitFieldDef[] } | null>(null);
  readonly d = signal<VersionDraft>(versionDraft(null));
  readonly errors = signal<Record<string, string>>({});
  readonly sorted = computed(() => [...(this.tpl()?.versions ?? [])].sort((a, b) => b.versionNo - a.versionNo));
  private id = '';

  stateText = (s: string) => T.states[s] ?? s;
  mins = (v: number) => n(T.minutes, v);
  hours = (v: number) => n(T.hours, v);
  nm = n;
  early = (v: string | null) => (v === 'block' ? T.earlyBlock : v === 'reason' ? T.earlyReason : T.dash);
  when = (v: string | null | undefined) => (v ? whenIn(v, this.zone) : T.dash);

  ngOnInit(): void {
    this.route.paramMap.subscribe((p) => {
      this.id = p.get('id') ?? '';
      void this.load();
    });
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.tpl.set(await this.api.get<PermitTemplateDetail>(`/checklists/permit-templates/${this.id}`));
    } catch (x) {
      this.error.set(x as ApiError);
    }
  }

  set(key: 'maxDuration' | 'leads' | 'minWait' | 'earlyClose' | 'retention', value: string): void {
    this.d.update((d) => ({ ...d, [key]: value }));
  }

  flag(value: boolean): void {
    this.d.update((d) => ({ ...d, cancelSigned: value }));
  }

  slot(i: number, key: keyof SlotDraft, value: string | boolean): void {
    this.d.update((d) => ({ ...d, slots: d.slots.map((s, j) => (j === i ? { ...s, [key]: value } : s)) }));
  }

  addSlot(): void {
    this.d.update((d) => ({ ...d, slots: [...d.slots, { meaning: '', signerRole: '', required: true }] }));
  }

  removeSlot(i: number): void {
    this.d.update((d) => ({ ...d, slots: d.slots.filter((_, j) => j !== i) }));
  }

  /** A new draft starts from the newest version's limits, fields and slots (the next number is the server's). */
  openNew(): void {
    const latest = this.sorted()[0] ?? null;
    this.errors.set({});
    this.failure.set(null);
    this.d.set(versionDraft(latest));
    this.editing.set({ id: null, versionNo: null, rowVersion: null, fieldsSchema: latest?.fieldsSchema ?? [] });
  }

  openEdit(v: PermitTemplateVersion): void {
    this.errors.set({});
    this.failure.set(null);
    this.d.set(versionDraft(v));
    this.editing.set({ id: v.id, versionNo: v.versionNo, rowVersion: v.rowVersion, fieldsSchema: v.fieldsSchema ?? [] });
  }

  close(): void {
    this.dirty.clear(this.formKey);
    this.editing.set(null);
  }

  async save(): Promise<void> {
    const ed = this.editing();
    if (!ed || this.busy()) return;
    this.failure.set(null);
    const errs = validateVersion(this.d());
    this.errors.set(errs);
    if (Object.keys(errs).length) return;
    const body = versionBody(this.d(), ed.fieldsSchema, ed.id ? ed.rowVersion : null);
    this.busy.set(true);
    try {
      if (ed.id) await this.api.put(`/checklists/permit-template-versions/${ed.id}`, body);
      else await this.api.post(`/checklists/permit-templates/${this.id}/versions`, body);
      this.dirty.clear(this.formKey);
      this.editing.set(null);
      this.saved.saved(ed.id ? n(T.saved, ed.versionNo ?? '') : T.created);
      await this.load();
    } catch (x) {
      this.failure.set(sentence(x, T.failed));
    } finally {
      this.busy.set(false);
    }
  }

  async publish(v: PermitTemplateVersion): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.api.post(`/checklists/permit-template-versions/${v.id}/publish`, {});
      this.saved.saved(n(T.published, v.versionNo));
      await this.load();
    } catch (x) {
      this.failure.set(sentence(x, T.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
