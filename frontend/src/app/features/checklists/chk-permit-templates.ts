import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { chk } from '../../core/strings/checklists';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { StatusBadge } from '../../shell/table/status-badge';
import { WoDialog } from '../work-orders/dialog';
import { CHK_PERMIT_TEMPLATE_FORM } from './form-keys';
import { PermitTemplateView, itemsOf } from './models';

interface PermitDraft { name: string; legallyRequired: boolean; validityHours: string; requiresNumber: boolean; active: boolean }

const BLANK: PermitDraft = { name: '', legallyRequired: false, validityHours: '', requiresNumber: false, active: true };

export function validatePermit(d: PermitDraft): Record<string, string> {
  const e: Record<string, string> = {};
  if (!d.name.trim()) e['name'] = chk.permit.nameRequired;
  const v = d.validityHours.trim();
  if (v && !(/^\d+$/.test(v) && Number(v) >= 1)) e['validity'] = chk.permit.validityBad;
  return e;
}

/**
 * The Permits tab of scr-chk-template-list (spec 4.1 permit_template, 13): permit template DEFINITIONS that checklist safety
 * items reference (the permit flow and the start gate are R4b). Name, legally required (states "No override at start"),
 * validity hours, requires a number, active. Changes need checklists.administer (form chk-permit-template); retiring is
 * Active off (history kept).
 */
@Component({
  selector: 'ww-chk-permit-templates',
  imports: [RouterLink, StateBanner, StatusBadge, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0} td{overflow-wrap:anywhere}`],
  template: `
    <div class="ww-actions">
      @if (canAdmin) { <button type="button" class="ww-btn ww-btn--primary" (click)="openNew()">{{ s.add }}</button> }
      @else { <button type="button" class="ww-btn" disabled aria-describedby="pt-why">{{ s.add }}</button><span class="ww-hint" id="pt-why">{{ s.needsAdmin }}</span> }
    </div>
    @if (loadError(); as e) {
      <ww-state [error]="e" [what]="s.what" (retry)="load()" />
    } @else if (rows(); as list) {
      @if (!list.length) {
        <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.name }}</th><th scope="col">{{ s.legal }}</th><th scope="col">{{ s.validityCol }}</th><th scope="col">{{ s.numberCol }}</th>
            <th scope="col">{{ s.status }}</th><th scope="col"><span class="ww-sr">{{ c.actions }}</span></th></tr></thead>
          <tbody>@for (r of list; track r.id) {
            <tr><td><a class="ww-rec" [routerLink]="['/checklists/permit-templates', r.id]">{{ r.name }}</a></td><td>{{ r.legallyRequired ? s.legalYes : c.no }}</td><td>{{ hours(r) }}</td><td>{{ r.requiresNumber ? c.yes : c.no }}</td>
              <td><ww-status-badge [label]="r.active ? c.active : c.retired" [tone]="r.active ? 'success' : 'neutral'" /></td>
              <td>@if (canAdmin) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="editName(r)" (click)="openEdit(r)">{{ c.edit }}</button> }</td></tr>
          }</tbody></table></div>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
    }

    @if (editing()) {
      <ww-wo-dialog [heading]="dialogTitle()" (dismissed)="close()">
        @let e = errors();
        @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ c.notSavedTitle }}</h2><p>{{ f }}</p></div></div> }
        <form class="ww-form" [attr.data-ww-form]="formKey" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); save()" novalidate>
          <div class="ww-field" [class.is-invalid]="e['name']"><label for="pt-n">{{ s.name }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="pt-n" name="pt-n" type="text" maxlength="200" [value]="d().name" (input)="set('name', $any($event.target).value)" [attr.aria-invalid]="!!e['name']" aria-describedby="pt-n-e" />
            @if (e['name']) { <span class="ww-error" id="pt-n-e">{{ e['name'] }}</span> }</div>
          <div class="ww-field"><div class="ww-check"><input type="checkbox" id="pt-l" name="pt-l" [checked]="d().legallyRequired" (change)="flag('legallyRequired', $any($event.target).checked)" aria-describedby="pt-l-h" /><label for="pt-l">{{ s.legal }}</label></div>
            <span class="ww-hint" id="pt-l-h">{{ s.legalHint }}</span></div>
          <div class="ww-field" [class.is-invalid]="e['validity']"><label for="pt-v">{{ s.validity }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="pt-v" name="pt-v" type="text" inputmode="numeric" maxlength="5" [value]="d().validityHours" (input)="set('validityHours', $any($event.target).value)" [attr.aria-invalid]="!!e['validity']" aria-describedby="pt-v-e" />
            @if (e['validity']) { <span class="ww-error" id="pt-v-e">{{ e['validity'] }}</span> }</div>
          <div class="ww-field"><div class="ww-check"><input type="checkbox" id="pt-num" name="pt-num" [checked]="d().requiresNumber" (change)="flag('requiresNumber', $any($event.target).checked)" /><label for="pt-num">{{ s.number }}</label></div></div>
          <div class="ww-field"><div class="ww-check"><input type="checkbox" id="pt-a" name="pt-a" [checked]="d().active" (change)="flag('active', $any($event.target).checked)" /><label for="pt-a">{{ s.active }}</label></div></div>
          @if (busy()) { <div role="status" class="ww-loading">{{ c.saving }}</div> }
          <div class="ww-formfoot">
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.save }}</button>
            <button class="ww-btn" type="button" (click)="close()">{{ c.cancel }}</button>
          </div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class ChkPermitTemplates implements OnInit {
  readonly s = chk.permit;
  readonly c = chk.common;
  readonly formKey = CHK_PERMIT_TEMPLATE_FORM;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  readonly canAdmin = this.session.can('checklists.administer');

  readonly rows = signal<PermitTemplateView[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly editing = signal<{ id: string | null; rowVersion: number | null } | null>(null);
  readonly d = signal<PermitDraft>({ ...BLANK });
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);

  editName = (r: PermitTemplateView) => fmt(this.s.editName, { name: r.name });
  dialogTitle = () => (this.editing()?.id ? fmt(this.s.editTitle, { name: this.d().name }) : this.s.addTitle);
  hours = (r: PermitTemplateView) => (r.validityHours ? fmt(this.s.hours, { h: r.validityHours }) : this.c.dash);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      const body = await this.api.get<unknown>('/checklists/permit-templates');
      this.rows.set([...itemsOf<PermitTemplateView>(body)].sort((a, b) => a.name.localeCompare(b.name)));
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  set(key: 'name' | 'validityHours', value: string): void {
    this.d.update((d) => ({ ...d, [key]: value }));
  }

  flag(key: 'legallyRequired' | 'requiresNumber' | 'active', value: boolean): void {
    this.d.update((d) => ({ ...d, [key]: value }));
  }

  openNew(): void {
    this.errors.set({});
    this.failure.set(null);
    this.d.set({ ...BLANK });
    this.editing.set({ id: null, rowVersion: null });
  }

  openEdit(r: PermitTemplateView): void {
    this.errors.set({});
    this.failure.set(null);
    this.d.set({ name: r.name, legallyRequired: r.legallyRequired, validityHours: r.validityHours ? String(r.validityHours) : '', requiresNumber: r.requiresNumber, active: r.active });
    this.editing.set({ id: r.id, rowVersion: r.rowVersion ?? null });
  }

  close(): void {
    this.dirty.clear(this.formKey);
    this.editing.set(null);
  }

  async save(): Promise<void> {
    const ed = this.editing();
    if (!ed || this.busy()) return;
    this.failure.set(null);
    const d = this.d();
    const errs = validatePermit(d);
    this.errors.set(errs);
    if (Object.keys(errs).length) return;
    const body = {
      name: d.name.trim(), legallyRequired: d.legallyRequired, validityHours: d.validityHours.trim() ? Number(d.validityHours.trim()) : null,
      requiresNumber: d.requiresNumber, active: d.active, ...(ed.id ? { rowVersion: ed.rowVersion } : {}),
    };
    this.busy.set(true);
    try {
      if (ed.id) await this.api.put(`/checklists/permit-templates/${ed.id}`, body);
      else await this.api.post('/checklists/permit-templates', body);
      this.dirty.clear(this.formKey);
      this.editing.set(null);
      this.saved.saved(fmt(this.s.saved, { name: body.name }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const f = x.fieldErrors();
      if (f['name']) this.errors.set({ name: f['name'] });
      else this.failure.set(x.problem?.detail || this.c.notSavedBody);
    } finally {
      this.busy.set(false);
    }
  }
}
