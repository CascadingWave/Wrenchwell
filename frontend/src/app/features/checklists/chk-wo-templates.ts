import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { chk } from '../../core/strings/checklists';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { StatusBadge } from '../../shell/table/status-badge';
import { WoDialog } from '../work-orders/dialog';
import { CHK_REASON_FORM, CHK_WO_TEMPLATE_FORM } from './form-keys';
import { TemplateListItem, WorkOrderTemplateView, itemsOf, numberOrNull } from './models';

interface WotDraft { name: string; title: string; description: string; typeId: string; priorityId: string; hours: string; checklistTemplateId: string; plannedWork: boolean }

const BLANK: WotDraft = { name: '', title: '', description: '', typeId: '', priorityId: '', hours: '', checklistTemplateId: '', plannedWork: false };

/** Client checks before any call (the server repeats them). */
export function validateWot(d: WotDraft): Record<string, string> {
  const s = chk.wot;
  const e: Record<string, string> = {};
  if (!d.name.trim()) e['name'] = s.nameRequired;
  const title = d.title.trim();
  if (!title) e['title'] = s.titleRequired;
  else if (title.length < 3 || title.length > 200) e['title'] = s.titleLength;
  if (!d.typeId) e['type'] = s.typeRequired;
  if (!d.priorityId) e['priority'] = s.priorityRequired;
  const h = numberOrNull(d.hours);
  if (h !== null && (Number.isNaN(h) || h < 0)) e['hours'] = s.hoursBad;
  return e;
}

const FIELD_OF: Record<string, string> = { name: 'name', title: 'title', typeId: 'type', priorityId: 'priority', estimatedHours: 'hours', checklistTemplateId: 'checklist' };

/**
 * The Work order templates tab of scr-chk-template-list (WOM-01 template path, contract F60): name, title, type, priority,
 * checklist and planned work; New and Edit in a dialog (form chk-wo-template, checklists.edit); Retire with a reason.
 * "Start from template" on scr-wom-add fills a new work order from these.
 */
@Component({
  selector: 'ww-chk-wo-templates',
  imports: [StateBanner, StatusBadge, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0} td{overflow-wrap:anywhere}`],
  template: `
    <div class="ww-actions">
      @if (canEdit) { <button type="button" class="ww-btn ww-btn--primary" (click)="openNew()">{{ s.add }}</button> }
      @else { <button type="button" class="ww-btn" disabled aria-describedby="wot-why">{{ s.add }}</button><span class="ww-hint" id="wot-why">{{ s.needsEdit }}</span> }
    </div>
    <ww-state [error]="actionError()" [what]="s.what" (retry)="load()" />
    @if (loadError(); as e) {
      <ww-state [error]="e" [what]="s.what" (retry)="load()" />
    } @else if (rows(); as list) {
      @if (!list.length) {
        <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.name }}</th><th scope="col">{{ s.title }}</th><th scope="col">{{ s.type }}</th><th scope="col">{{ s.priority }}</th>
            <th scope="col">{{ s.checklist }}</th><th scope="col">{{ s.status }}</th><th scope="col"><span class="ww-sr">{{ c.actions }}</span></th></tr></thead>
          <tbody>@for (r of list; track r.id) {
            <tr><td>{{ r.name }}</td><td>{{ r.title }}</td><td>{{ r.typeLabel ?? typeName(r.typeId) }}</td><td>{{ r.priorityLabel ?? priorityName(r.priorityId) }}</td>
              <td>{{ r.checklistTemplateName ?? checklistName(r.checklistTemplateId) }}</td>
              <td><ww-status-badge [label]="r.status === 'retired' ? c.retired : c.active" [tone]="r.status === 'retired' ? 'neutral' : 'success'" /></td>
              <td>@if (canEdit && r.status !== 'retired') {
                <div class="ww-rowact"><button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="editName(r)" (click)="openEdit(r)">{{ c.edit }}</button>
                  <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="retireName(r)" (click)="openRetire(r)">{{ s.retire }}</button></div>
              }</td></tr>
          }</tbody></table></div>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
    }

    @if (editing()) {
      <ww-wo-dialog [heading]="dialogTitle()" (dismissed)="close()">
        @let e = errors();
        @if (summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ summary() }}</h2></div></div> }
        @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ c.notSavedTitle }}</h2><p>{{ f }}</p></div></div> }
        <form class="ww-form" [attr.data-ww-form]="formKey" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); save()" novalidate>
          <div class="ww-field" [class.is-invalid]="e['name']"><label for="wot-n">{{ s.name }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="wot-n" name="wot-n" type="text" maxlength="200" [value]="d().name" (input)="set('name', $any($event.target).value)" [attr.aria-invalid]="!!e['name']" aria-describedby="wot-n-e" />
            @if (e['name']) { <span class="ww-error" id="wot-n-e">{{ e['name'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['title']"><label for="wot-t">{{ s.title }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="wot-t" name="wot-t" type="text" maxlength="200" [value]="d().title" (input)="set('title', $any($event.target).value)" [attr.aria-invalid]="!!e['title']" aria-describedby="wot-t-e" />
            @if (e['title']) { <span class="ww-error" id="wot-t-e">{{ e['title'] }}</span> }</div>
          <div class="ww-field"><label for="wot-d">{{ s.description }} <span class="ww-req">{{ c.opt }}</span></label>
            <textarea class="ww-textarea" id="wot-d" name="wot-d" rows="3" maxlength="4000" [value]="d().description" (input)="set('description', $any($event.target).value)"></textarea></div>
          <div class="ww-field" [class.is-invalid]="e['type']"><label for="wot-ty">{{ s.type }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="wot-ty" name="wot-ty" (change)="set('typeId', $any($event.target).value)" [attr.aria-invalid]="!!e['type']" aria-describedby="wot-ty-e">
              <option value="" [selected]="!d().typeId">{{ s.chooseType }}</option>
              @for (t of types(); track t.valueId) { <option [value]="t.valueId" [selected]="t.valueId === d().typeId">{{ t.label }}</option> }
            </select>
            @if (e['type']) { <span class="ww-error" id="wot-ty-e">{{ e['type'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['priority']"><label for="wot-p">{{ s.priority }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="wot-p" name="wot-p" (change)="set('priorityId', $any($event.target).value)" [attr.aria-invalid]="!!e['priority']" aria-describedby="wot-p-e">
              <option value="" [selected]="!d().priorityId">{{ s.choosePriority }}</option>
              @for (p of priorities(); track p.valueId) { <option [value]="p.valueId" [selected]="p.valueId === d().priorityId">{{ p.label }}</option> }
            </select>
            @if (e['priority']) { <span class="ww-error" id="wot-p-e">{{ e['priority'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['hours']"><label for="wot-h">{{ s.hours }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="wot-h" name="wot-h" type="text" inputmode="decimal" maxlength="12" [value]="d().hours" (input)="set('hours', $any($event.target).value)" [attr.aria-invalid]="!!e['hours']" aria-describedby="wot-h-e" />
            @if (e['hours']) { <span class="ww-error" id="wot-h-e">{{ e['hours'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['checklist']"><label for="wot-c">{{ s.checklist }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="wot-c" name="wot-c" (change)="set('checklistTemplateId', $any($event.target).value)" [attr.aria-invalid]="!!e['checklist']" aria-describedby="wot-c-e">
              <option value="" [selected]="!d().checklistTemplateId">{{ s.noChecklist }}</option>
              @for (t of checklists(); track t.id) { <option [value]="t.id" [selected]="t.id === d().checklistTemplateId">{{ t.name }}</option> }
            </select>
            @if (e['checklist']) { <span class="ww-error" id="wot-c-e">{{ e['checklist'] }}</span> }</div>
          <div class="ww-field"><div class="ww-check"><input type="checkbox" id="wot-pl" name="wot-pl" [checked]="d().plannedWork" (change)="setPlanned($any($event.target).checked)" /><label for="wot-pl">{{ s.planned }}</label></div></div>
          @if (busy()) { <div role="status" class="ww-loading">{{ c.saving }}</div> }
          <div class="ww-formfoot">
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.save }}</button>
            <button class="ww-btn" type="button" (click)="close()">{{ c.cancel }}</button>
          </div>
        </form>
      </ww-wo-dialog>
    }

    @if (retiring(); as r) {
      <ww-wo-dialog [heading]="retireTitle(r)" [intro]="s.retireBody" (dismissed)="closeRetire()">
        <form class="ww-form" [attr.data-ww-form]="reasonKey" (submit)="$event.preventDefault(); retire(r)" novalidate>
          <div class="ww-field" [class.is-invalid]="reasonError()"><label for="wot-r">{{ c.reasonLabel }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-textarea" id="wot-r" name="wot-r" rows="2" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)" [attr.aria-invalid]="!!reasonError()" aria-describedby="wot-r-e"></textarea>
            @if (reasonError()) { <span class="ww-error" id="wot-r-e">{{ reasonError() }}</span> }</div>
          <div class="ww-formfoot">
            <button class="ww-btn ww-btn--danger" type="submit" [disabled]="busy()">{{ s.retire }}</button>
            <button class="ww-btn" type="button" (click)="closeRetire()">{{ c.cancel }}</button>
          </div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class ChkWorkOrderTemplates implements OnInit {
  readonly s = chk.wot;
  readonly c = chk.common;
  readonly formKey = CHK_WO_TEMPLATE_FORM;
  readonly reasonKey = CHK_REASON_FORM;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  readonly canEdit = this.session.can('checklists.edit');

  readonly rows = signal<WorkOrderTemplateView[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly types = signal<{ valueId: string; label: string }[]>([]);
  readonly priorities = signal<{ valueId: string; label: string }[]>([]);
  readonly checklists = signal<TemplateListItem[]>([]);
  readonly editing = signal<{ id: string | null; rowVersion: number | null } | null>(null);
  readonly d = signal<WotDraft>({ ...BLANK });
  readonly errors = signal<Record<string, string>>({});
  readonly summary = signal<string | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly retiring = signal<WorkOrderTemplateView | null>(null);
  readonly reason = signal('');
  readonly reasonError = signal<string | null>(null);

  editName = (r: WorkOrderTemplateView) => fmt(this.s.editName, { name: r.name });
  retireName = (r: WorkOrderTemplateView) => fmt(this.s.retireName, { name: r.name });
  retireTitle = (r: WorkOrderTemplateView) => fmt(this.s.retireTitle, { name: r.name });
  dialogTitle = () => (this.editing()?.id ? fmt(this.s.editTitle, { name: this.d().name }) : this.s.addTitle);
  typeName = (id: string | null) => this.types().find((t) => t.valueId === id)?.label ?? this.c.dash;
  priorityName = (id: string | null) => this.priorities().find((t) => t.valueId === id)?.label ?? this.c.dash;
  checklistName = (id: string | null | undefined) => (id ? (this.checklists().find((t) => t.id === id)?.name ?? this.c.dash) : this.c.dash);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      const [list, lookups, templates] = await Promise.all([
        this.api.get<unknown>('/checklists/work-order-templates'),
        this.session.can('work_orders.view')
          ? this.api.get<{ types: { valueId: string; label: string }[]; priorities: { valueId: string; label: string; rank: number }[] }>('/work-orders/lookups')
          : Promise.resolve({ types: [], priorities: [] }),
        this.api.get<unknown>('/checklists/templates', { pageSize: 200 }),
      ]);
      this.types.set(lookups.types);
      this.priorities.set([...lookups.priorities].sort((a, b) => ((a as { rank?: number }).rank ?? 0) - ((b as { rank?: number }).rank ?? 0)));
      this.checklists.set(itemsOf<TemplateListItem>(templates).filter((t) => t.status !== 'withdrawn').sort((a, b) => a.name.localeCompare(b.name)));
      this.rows.set([...itemsOf<WorkOrderTemplateView>(list)].sort((a, b) => a.name.localeCompare(b.name)));
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  set(key: keyof WotDraft, value: string): void {
    this.d.update((d) => ({ ...d, [key]: value }));
  }

  setPlanned(v: boolean): void {
    this.d.update((d) => ({ ...d, plannedWork: v }));
  }

  openNew(): void {
    this.reset();
    this.d.set({ ...BLANK });
    this.editing.set({ id: null, rowVersion: null });
  }

  openEdit(r: WorkOrderTemplateView): void {
    this.reset();
    this.d.set({
      name: r.name, title: r.title, description: r.description ?? '', typeId: r.typeId ?? '', priorityId: r.priorityId ?? '',
      hours: r.estimatedHours === null || r.estimatedHours === undefined ? '' : String(r.estimatedHours), checklistTemplateId: r.checklistTemplateId ?? '', plannedWork: !!r.plannedWork,
    });
    this.editing.set({ id: r.id, rowVersion: r.rowVersion ?? null });
  }

  private reset(): void {
    this.errors.set({});
    this.summary.set(null);
    this.failure.set(null);
  }

  /** Cancel and Esc discard the entries (the form's unsaved key is cleared). */
  close(): void {
    this.dirty.clear(this.formKey);
    this.editing.set(null);
  }

  async save(): Promise<void> {
    const ed = this.editing();
    if (!ed || this.busy()) return;
    this.failure.set(null);
    const d = this.d();
    if (this.show(validateWot(d))) return;
    const body = {
      name: d.name.trim(), title: d.title.trim(), description: d.description.trim() || null, typeId: d.typeId, priorityId: d.priorityId, assetClassId: null,
      estimatedHours: numberOrNull(d.hours), checklistTemplateId: d.checklistTemplateId || null, requiredQualificationTypeIds: [], plannedWork: d.plannedWork,
      ...(ed.id ? { rowVersion: ed.rowVersion } : {}),
    };
    this.busy.set(true);
    try {
      if (ed.id) await this.api.put(`/checklists/work-order-templates/${ed.id}`, body);
      else await this.api.post('/checklists/work-order-templates', body);
      this.dirty.clear(this.formKey);
      this.editing.set(null);
      this.saved.saved(fmt(this.s.saved, { name: body.name }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const errs: Record<string, string> = {};
      for (const [k, m] of Object.entries(x.fieldErrors())) if (FIELD_OF[k]) errs[FIELD_OF[k]] = m;
      if (!this.show(errs)) this.failure.set(x.problem?.detail || this.c.notSavedBody);
    } finally {
      this.busy.set(false);
    }
  }

  private show(errs: Record<string, string>): boolean {
    this.errors.set(errs);
    const n = Object.keys(errs).length;
    this.summary.set(n === 0 ? null : n === 1 ? this.c.fixField : fmt(this.c.fixFields, { count: n }));
    if (n) setTimeout(() => (document.querySelector('[role="dialog"] [aria-invalid="true"]') as HTMLElement | null)?.focus());
    return n > 0;
  }

  openRetire(r: WorkOrderTemplateView): void {
    this.reason.set('');
    this.reasonError.set(null);
    this.retiring.set(r);
  }

  closeRetire(): void {
    this.dirty.clear(this.reasonKey);
    this.retiring.set(null);
  }

  async retire(r: WorkOrderTemplateView): Promise<void> {
    if (this.busy()) return;
    const reason = this.reason().trim();
    if (!reason) {
      this.reasonError.set(this.c.reasonRequired);
      return;
    }
    this.busy.set(true);
    this.actionError.set(null);
    try {
      await this.api.post(`/checklists/work-order-templates/${r.id}/retire`, { reason, rowVersion: r.rowVersion ?? 0 });
      this.dirty.clear(this.reasonKey);
      this.retiring.set(null);
      this.saved.saved(fmt(this.s.retired, { name: r.name }));
      await this.load();
    } catch (x) {
      this.dirty.clear(this.reasonKey);
      this.retiring.set(null);
      this.actionError.set(x as ApiError);
    } finally {
      this.busy.set(false);
    }
  }
}
