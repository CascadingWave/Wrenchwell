import { ChangeDetectionStrategy, ChangeDetectorRef, Component, OnInit, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { wo } from '../../core/strings/work-orders';
import { wo4 } from '../../core/strings/work-orders-r4a';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { StatusBadge } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { MainAction } from '../../shell/table/main-action';
import { CreateAttempt } from './client-id';
import { WoDialog } from './dialog';
import { WOM_TYPE_FORM } from './form-keys';
import { WoFieldRequirements } from './wo-field-requirements';
import { w6 } from '../../core/strings/work-orders-r6a';
import { WoCloseoutSettings } from './wo-closeout-settings';
import { WoLaborRates } from './wo-labor-rates';
import { w6b } from '../../core/strings/work-orders-r6b';
import { CLOSEOUT_LEVELS, WorkOrderTypeView, levelText, problemDetail } from './models';

interface TypeDraft {
  label: string;
  closeoutLevel: string;
  approvalRequired: boolean;
  verificationRequired: boolean;
  plannedDefault: boolean;
  regulated: boolean;
  active: boolean;
}

type TypesTab = 'types' | 'closeout' | 'rates';

/**
 * scr-wom-type-list (/admin/work-order-types; WOM-03): the organization's work order types with their closeout level (one
 * of the four fixed codes), approval, verifier, planned default and regulated flags. Add and edit in a dialog (form
 * wom-type), work_orders.administer; others read. A type in use keeps its orders' closeout level snapshots; types are set
 * Inactive, never deleted. R2b WOM-40: the custom field requirements per type follow the table (ww-wo-field-requirements).
 * R6a WOM-03 (Closeout spec 7): tabs Types and Closeout settings (the closeout per type, edited with the type dialog, and the
 * organization's closeout settings). R6b WOM-18 AC2 (F111): tab Labour rates (versions by role, append-only).
 */
@Component({
  selector: 'ww-wo-types',
  imports: [RouterLink, StateBanner, StatusBadge, ListFoot, MainAction, WoDialog, WoFieldRequirements, WoCloseoutSettings, WoLaborRates],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'ww-wo' },
  styles: [`
    .ww-wo-tabs{display:flex;flex-wrap:wrap;border-bottom:1px solid var(--ww-border);margin-bottom:var(--ww-s4)}
    .ww-wo-tabs button{all:unset;box-sizing:border-box;display:inline-flex;align-items:center;min-height:44px;padding:0 var(--ww-s4);color:var(--ww-ink);cursor:pointer;border-bottom:3px solid transparent}
    .ww-wo-tabs button[aria-selected="true"]{color:var(--ww-brand-dark);font-weight:600;border-bottom-color:var(--ww-brand-dark)}
    .ww-wo-tabs button:focus-visible{outline:2px solid var(--ww-focus);outline-offset:-2px}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/work-orders">{{ wo.list.title }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p>
        @if (canChecklists) { <p class="ww-sub"><a routerLink="/checklists/templates">{{ checklistsLink }}</a></p> }</div>
      <ww-main-action [label]="s.add" [disabledReason]="canAdmin ? '' : c.readOnlyWhy" (act)="openAdd()" />
    </div>
    <ww-state [error]="actionError()" [what]="s.what" (retry)="load()" />
    <div class="ww-wo-tabs" role="tablist" [attr.aria-label]="s.title">
      @for (t of tabs; track t.id) {
        <button type="button" role="tab" [id]="'tab-' + t.id" aria-controls="panel" [attr.aria-selected]="tab() === t.id" [attr.tabindex]="tab() === t.id ? 0 : -1"
          (click)="tab.set(t.id)" (keydown)="tabKey($event)">{{ t.label }}</button>
      }
    </div>
    <div id="panel" role="tabpanel" [attr.aria-labelledby]="'tab-' + tab()">
    @if (tab() === 'closeout') {
      <ww-wo-closeout-settings [types]="types() ?? []" (edit)="openEdit($event)" />
    } @else if (tab() === 'rates') {
      <!-- R6b WOM-18 AC2 (F111): labour rate versions, append-only -->
      <ww-wo-labor-rates />
    } @else if (loadError(); as e) {
      <ww-state [error]="e" [what]="s.what" (retry)="load()" />
    } @else if (types(); as list) {
      @if (!list.length) {
        <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.name }}</th><th scope="col">{{ s.level }}</th><th scope="col">{{ s.approval }}</th><th scope="col">{{ s.verifier }}</th>
            <th scope="col">{{ s.planned }}</th><th scope="col">{{ s.regulated }}</th><th scope="col">{{ s.statusCol }}</th><th scope="col">{{ s.inUse }}</th>
            <th scope="col"><span class="ww-sr">{{ s.actions }}</span></th></tr></thead>
          <tbody>@for (t of list; track t.valueId) {
            <tr><td>{{ t.label }}</td><td>{{ level(t.closeoutLevel) }}</td><td>{{ yesNo(t.approvalRequired) }}</td><td>{{ yesNo(t.verificationRequired) }}</td>
              <td>{{ yesNo(t.plannedDefault) }}</td><td>{{ yesNo(t.regulated) }}</td>
              <td><ww-status-badge [label]="t.active ? c.active : c.inactive" [tone]="t.active ? 'success' : 'neutral'" /></td>
              <td>{{ yesNo(t.inUse) }}</td>
              <td>@if (canAdmin) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="editName(t)" (click)="openEdit(t)">{{ s.edit }}</button> }</td></tr>
          }</tbody></table></div>
        <ww-list-foot [shown]="list.length" [total]="list.length" [noun]="s.noun" [showZone]="false" />
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
    }
    @if (tab() === 'types') {
    <!-- R2b WOM-40: which custom fields each type requires, and when -->
    <ww-wo-field-requirements />
    }
    </div>
    @if (editingType() !== undefined) {
      <ww-wo-dialog [heading]="dialogTitle()" (dismissed)="close()">
        @let e = errors();
        <form class="ww-form" [attr.data-ww-form]="formKey" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); save()" novalidate>
          <div class="ww-field" [class.is-invalid]="e['label']"><label for="ty-n">{{ s.name }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="ty-n" name="ty-n" type="text" maxlength="200" [value]="d().label" (input)="set('label', $any($event.target).value)"
              [attr.aria-invalid]="!!e['label']" aria-describedby="ty-n-e" />
            @if (e['label']) { <span class="ww-error" id="ty-n-e">{{ e['label'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['level']"><label for="ty-l">{{ s.level }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="ty-l" name="ty-l" (change)="set('closeoutLevel', $any($event.target).value)" [attr.aria-invalid]="!!e['level']" aria-describedby="ty-l-h ty-l-e">
              <option value="" [selected]="!d().closeoutLevel">{{ s.chooseLevel }}</option>
              @for (l of levels; track l) { <option [value]="l" [selected]="l === d().closeoutLevel">{{ level(l) }}</option> }
            </select>
            @if (editingType()?.inUse) { <span class="ww-hint" id="ty-l-h">{{ s.inUseNote }}</span> }
            @if (e['level']) { <span class="ww-error" id="ty-l-e">{{ e['level'] }}</span> }</div>
          <div class="ww-check"><input type="checkbox" id="ty-a" name="ty-a" [checked]="d().approvalRequired" (change)="set('approvalRequired', $any($event.target).checked)" /><label for="ty-a">{{ s.approvalLabel }}</label></div>
          <div class="ww-check"><input type="checkbox" id="ty-v" name="ty-v" [checked]="d().verificationRequired" (change)="set('verificationRequired', $any($event.target).checked)" /><label for="ty-v">{{ s.verifierLabel }}</label></div>
          <div class="ww-check"><input type="checkbox" id="ty-p" name="ty-p" [checked]="d().plannedDefault" (change)="set('plannedDefault', $any($event.target).checked)" /><label for="ty-p">{{ s.plannedLabel }}</label></div>
          <div class="ww-check"><input type="checkbox" id="ty-r" name="ty-r" [checked]="d().regulated" (change)="set('regulated', $any($event.target).checked)" /><label for="ty-r">{{ s.regulatedLabel }}</label></div>
          <div class="ww-check"><input type="checkbox" id="ty-act" name="ty-act" [checked]="d().active" (change)="set('active', $any($event.target).checked)" /><label for="ty-act">{{ s.activeLabel }}</label></div>
          @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
          <div class="ww-dialog-actions">
            <button type="button" class="ww-btn" (click)="close()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ c.save }}</button>
          </div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class WorkOrderTypesPage implements OnInit {
  readonly wo = wo;
  readonly s = wo.types;
  readonly c = wo.common;
  readonly formKey = WOM_TYPE_FORM;
  readonly levels = CLOSEOUT_LEVELS;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly cdr = inject(ChangeDetectorRef);
  readonly canAdmin = this.session.can('work_orders.administer');
  /** R4a: the link to Checklist templates (no new menu item: the initial bundle is at its budget). */
  readonly checklistsLink = wo4.links.checklistTemplates;
  readonly canChecklists = this.session.can('checklists.view');
  private readonly attempt = new CreateAttempt();

  readonly types = signal<WorkOrderTypeView[] | null>(null);
  /** R6a: Types (the list) and Closeout settings. */
  readonly tabs: { id: TypesTab; label: string }[] = [
    { id: 'types', label: w6.settings.typesTab }, { id: 'closeout', label: w6.settings.tab },
    // R6b F111: the labour rates, for work_orders.view_costs holders (the API answers 403 otherwise)
    ...(this.session.can('work_orders.view_costs') ? [{ id: 'rates' as TypesTab, label: w6b.rates.tab }] : []),
  ];
  readonly tab = signal<TypesTab>('types');
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  /** undefined: no dialog; null: adding; a type: editing it. */
  readonly editingType = signal<WorkOrderTypeView | null | undefined>(undefined);
  readonly d = signal<TypeDraft>(this.blank());
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);

  level = (code: string | null) => levelText(code);
  yesNo = (b: boolean) => (b ? this.c.yes : this.c.no);
  editName = (t: WorkOrderTypeView) => fmt(this.s.editNamed, { name: t.label });
  dialogTitle = () => {
    const t = this.editingType();
    return t ? fmt(this.s.editTitle, { name: t.label }) : this.s.addTitle;
  };

  ngOnInit(): void {
    void this.load();
  }

  /** Arrow keys move between the two tabs (tabs pattern). */
  tabKey(e: KeyboardEvent): void {
    if (!['ArrowRight', 'ArrowLeft', 'Home', 'End'].includes(e.key)) return;
    e.preventDefault();
    const ids = this.tabs.map((t) => t.id);
    const i = ids.indexOf(this.tab());
    const next = e.key === 'Home' ? ids[0] : e.key === 'End' ? ids[ids.length - 1] : ids[(i + (e.key === 'ArrowRight' ? 1 : ids.length - 1)) % ids.length];
    this.tab.set(next);
    setTimeout(() => document.getElementById(`tab-${next}`)?.focus());
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.actionError.set(null);
    try {
      this.types.set(await this.api.get<WorkOrderTypeView[]>('/work-orders/settings/types'));
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  private blank(): TypeDraft {
    return { label: '', closeoutLevel: '', approvalRequired: false, verificationRequired: false, plannedDefault: false, regulated: false, active: true };
  }

  openAdd(): void {
    this.d.set(this.blank());
    this.attempt.reset();
    this.open(null);
  }

  openEdit(t: WorkOrderTypeView): void {
    this.d.set({
      label: t.label, closeoutLevel: t.closeoutLevel ?? '', approvalRequired: t.approvalRequired, verificationRequired: t.verificationRequired,
      plannedDefault: t.plannedDefault, regulated: t.regulated, active: t.active,
    });
    this.open(t);
  }

  private open(t: WorkOrderTypeView | null): void {
    this.errors.set({});
    this.failure.set(null);
    this.editingType.set(t);
    this.cdr.detectChanges();
  }

  set<K extends keyof TypeDraft>(key: K, value: TypeDraft[K]): void {
    this.d.update((d) => ({ ...d, [key]: value }));
    this.attempt.reset();
  }

  close(): void {
    this.dirty.clear(this.formKey);
    this.editingType.set(undefined);
  }

  async save(): Promise<void> {
    if (this.busy()) return;
    const d = this.d();
    const errs: Record<string, string> = {};
    if (!d.label.trim()) errs['label'] = this.s.nameRequired;
    else if (d.label.trim().length > 200) errs['label'] = fmt(this.c.tooLong, { max: 200 });
    if (!d.closeoutLevel) errs['level'] = this.s.levelRequired;
    this.errors.set(errs);
    if (Object.keys(errs).length) return;
    const editing = this.editingType();
    this.busy.set(true);
    this.failure.set(null);
    const body = { ...d, label: d.label.trim() };
    try {
      const saved = editing
        ? await this.api.put<WorkOrderTypeView>(`/work-orders/settings/types/${editing.valueId}`, { ...body, rowVersion: editing.rowVersion })
        : await this.api.post<WorkOrderTypeView>('/work-orders/settings/types', body, this.attempt.headers());
      this.attempt.reset();
      this.close();
      this.toast.show(fmt(this.s.saved, { name: saved.label }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const f = x.fieldErrors();
      const fe: Record<string, string> = {};
      if (f['label']) fe['label'] = f['label'];
      if (f['closeoutLevel']) fe['level'] = f['closeoutLevel'];
      if (Object.keys(fe).length) this.errors.set(fe);
      else if (x.status === 412) {
        this.close();
        this.actionError.set(x);
      } else this.failure.set(problemDetail(x) || this.c.notSavedBody);
    } finally {
      this.busy.set(false);
    }
  }
}
