import { ChangeDetectionStrategy, ChangeDetectorRef, Component, OnInit, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { wo } from '../../core/strings/work-orders';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { StatusBadge } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { WoDialog } from './dialog';
import { WOM_PRIORITY_FORM } from './form-keys';
import { BREACH_ACTIONS, CLOCK_BASES, WorkOrderPriorityView, problemDetail, targetText } from './models';

export interface PriorityDraft {
  label: string;
  rank: string;
  target: string;
  clockBasis: string;
  breachAction: string;
  emergency: boolean;
  active: boolean;
}

/** Client checks of the priority dialog (the server repeats every one). Keys: label, rank, target. */
export function validatePriority(d: PriorityDraft): Record<string, string> {
  const s = wo.priorities;
  const e: Record<string, string> = {};
  const label = d.label.trim();
  if (!label) e['label'] = s.nameRequired;
  else if (label.length > 200) e['label'] = fmt(wo.common.tooLong, { max: 200 });
  if (!/^\d+$/.test(d.rank.trim()) || Number(d.rank.trim()) < 1) e['rank'] = s.rankWhole;
  const t = d.target.trim();
  if (t && (!/^\d+$/.test(t) || Number(t) < 1)) e['target'] = s.targetWhole;
  return e;
}

/** The server's field names mapped to the dialog's field keys. */
const FIELD_OF: Record<string, string> = { label: 'label', rank: 'rank', responseTargetMinutes: 'target', clockBasis: 'basis', breachAction: 'breach' };

/**
 * scr-wom-priority-list (/admin/work-order-priorities; WOM-06): the organization's priorities with rank, response target
 * (minutes; empty = no clock), clock basis (wall or business hours), what happens when the target passes, and the emergency
 * level. Edit in a dialog (form wom-priority), work_orders.administer; others read. The API has no add or delete here: the
 * priorities come from the setup defaults and are set Inactive, never deleted. Changing a target never alters a clock that
 * already started (the server keeps the target captured at start; the dialog says so). Server refusals (422, 409) are shown
 * as the server words them.
 */
@Component({
  selector: 'ww-wo-priorities',
  imports: [RouterLink, StateBanner, StatusBadge, ListFoot, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'ww-wo' },
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/work-orders">{{ wo.list.title }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
    </div>
    @if (!canAdmin) { <p><ww-status-badge [label]="s.readOnly" tone="info" /> <span class="ww-hint">{{ c.readOnlyWhy }}</span></p> }
    <ww-state [error]="actionError()" [what]="s.what" (retry)="load()" />
    @if (loadError(); as e) {
      <ww-state [error]="e" [what]="s.what" (retry)="load()" />
    } @else if (list(); as rows) {
      @if (!rows.length) {
        <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col" class="ww-r">{{ s.rank }}</th><th scope="col">{{ s.name }}</th><th scope="col" class="ww-r">{{ s.target }}</th>
            <th scope="col">{{ s.basis }}</th><th scope="col">{{ s.breach }}</th><th scope="col">{{ s.emergencyCol }}</th><th scope="col">{{ s.statusCol }}</th>
            <th scope="col">{{ s.inUse }}</th><th scope="col"><span class="ww-sr">{{ s.actions }}</span></th></tr></thead>
          <tbody>@for (p of rows; track p.valueId) {
            <tr><td class="ww-r">{{ p.rank }}</td><td>{{ p.label }}</td><td class="ww-r">{{ target(p.responseTargetMinutes) }}</td>
              <td>{{ basis(p.clockBasis) }}</td><td>{{ breach(p.breachAction) }}</td><td>{{ yesNo(p.emergency) }}</td>
              <td><ww-status-badge [label]="p.active ? c.active : c.inactive" [tone]="p.active ? 'success' : 'neutral'" /></td>
              <td>{{ yesNo(p.inUse) }}</td>
              <td>@if (canAdmin) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="editName(p)" (click)="openEdit(p)">{{ s.edit }}</button> }</td></tr>
          }</tbody></table></div>
        <ww-list-foot [shown]="rows.length" [total]="rows.length" [noun]="s.noun" [showZone]="false" />
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
    }
    @if (editing(); as p) {
      <ww-wo-dialog [heading]="dialogTitle(p)" (dismissed)="close()">
        @let e = errors();
        <form class="ww-form" [attr.data-ww-form]="formKey" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); save()" novalidate>
          @if (p.inUse) { <p class="ww-hint">{{ s.inUseNote }}</p> }
          <div class="ww-field" [class.is-invalid]="e['label']"><label for="pr-n">{{ s.nameLabel }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="pr-n" name="pr-n" type="text" maxlength="200" [value]="d().label" (input)="set('label', $any($event.target).value)"
              [attr.aria-invalid]="!!e['label']" aria-describedby="pr-n-e" />
            @if (e['label']) { <span class="ww-error" id="pr-n-e">{{ e['label'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['rank']"><label for="pr-r">{{ s.rankLabel }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="pr-r" name="pr-r" type="text" inputmode="numeric" maxlength="5" [value]="d().rank" (input)="set('rank', $any($event.target).value)"
              [attr.aria-invalid]="!!e['rank']" aria-describedby="pr-r-h pr-r-e" />
            <span class="ww-hint" id="pr-r-h">{{ s.rankHint }}</span>
            @if (e['rank']) { <span class="ww-error" id="pr-r-e">{{ e['rank'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['target']"><label for="pr-t">{{ s.targetLabel }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="pr-t" name="pr-t" type="text" inputmode="numeric" maxlength="7" [value]="d().target" (input)="set('target', $any($event.target).value)"
              [attr.aria-invalid]="!!e['target']" aria-describedby="pr-t-h pr-t-e" />
            <span class="ww-hint" id="pr-t-h">{{ s.targetHint }}</span>
            @if (e['target']) { <span class="ww-error" id="pr-t-e">{{ e['target'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['basis']"><label for="pr-b">{{ s.basisLabel }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="pr-b" name="pr-b" (change)="set('clockBasis', $any($event.target).value)" [attr.aria-invalid]="!!e['basis']" aria-describedby="pr-b-e">
              @for (b of bases; track b) { <option [value]="b" [selected]="b === d().clockBasis">{{ basis(b) }}</option> }
            </select>
            @if (e['basis']) { <span class="ww-error" id="pr-b-e">{{ e['basis'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['breach']"><label for="pr-a">{{ s.breachLabel }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="pr-a" name="pr-a" (change)="set('breachAction', $any($event.target).value)" [attr.aria-invalid]="!!e['breach']" aria-describedby="pr-a-e">
              @for (a of actions; track a) { <option [value]="a" [selected]="a === d().breachAction">{{ breach(a) }}</option> }
            </select>
            @if (e['breach']) { <span class="ww-error" id="pr-a-e">{{ e['breach'] }}</span> }</div>
          <div class="ww-check"><input type="checkbox" id="pr-e" name="pr-e" [checked]="d().emergency" (change)="set('emergency', $any($event.target).checked)" /><label for="pr-e">{{ s.emergencyLabel }}</label></div>
          <div class="ww-check"><input type="checkbox" id="pr-act" name="pr-act" [checked]="d().active" (change)="set('active', $any($event.target).checked)" /><label for="pr-act">{{ s.activeLabel }}</label></div>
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
export class WorkOrderPrioritiesPage implements OnInit {
  readonly wo = wo;
  readonly s = wo.priorities;
  readonly c = wo.common;
  readonly formKey = WOM_PRIORITY_FORM;
  readonly bases = CLOCK_BASES;
  readonly actions = BREACH_ACTIONS;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly cdr = inject(ChangeDetectorRef);
  readonly canAdmin = this.session.can('work_orders.administer');

  readonly list = signal<WorkOrderPriorityView[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly editing = signal<WorkOrderPriorityView | null>(null);
  readonly d = signal<PriorityDraft>({ label: '', rank: '', target: '', clockBasis: 'wall', breachAction: 'notify_supervisor', emergency: false, active: true });
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);

  target = (m: number | null) => targetText(m);
  basis = (code: string) => wo.clockBasis[code] ?? code;
  breach = (code: string) => wo.breachAction[code] ?? code;
  yesNo = (b: boolean) => (b ? this.c.yes : this.c.no);
  editName = (p: WorkOrderPriorityView) => fmt(this.s.editNamed, { name: p.label });
  dialogTitle = (p: WorkOrderPriorityView) => fmt(this.s.editTitle, { name: p.label });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.actionError.set(null);
    try {
      const rows = await this.api.get<WorkOrderPriorityView[]>('/work-orders/settings/priorities');
      this.list.set([...rows].sort((a, b) => a.rank - b.rank || a.label.localeCompare(b.label)));
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  /** Opens the dialog with the row's saved values (so a Cancel discards whatever was typed before). */
  openEdit(p: WorkOrderPriorityView): void {
    this.d.set({
      label: p.label, rank: String(p.rank), target: p.responseTargetMinutes === null ? '' : String(p.responseTargetMinutes),
      clockBasis: p.clockBasis, breachAction: p.breachAction, emergency: p.emergency, active: p.active,
    });
    this.errors.set({});
    this.failure.set(null);
    this.editing.set(p);
    this.cdr.detectChanges();
  }

  set<K extends keyof PriorityDraft>(key: K, value: PriorityDraft[K]): void {
    this.d.update((d) => ({ ...d, [key]: value }));
  }

  /** Cancel and Esc: the entries are discarded and the form's unsaved key cleared. */
  close(): void {
    this.dirty.clear(this.formKey);
    this.editing.set(null);
    this.errors.set({});
    this.failure.set(null);
  }

  async save(): Promise<void> {
    const p = this.editing();
    if (!p || this.busy()) return;
    const d = this.d();
    const errs = validatePriority(d);
    this.errors.set(errs);
    this.failure.set(null);
    if (Object.keys(errs).length) {
      setTimeout(() => document.getElementById(errs['label'] ? 'pr-n' : errs['rank'] ? 'pr-r' : 'pr-t')?.focus());
      return;
    }
    this.busy.set(true);
    try {
      const saved = await this.api.put<WorkOrderPriorityView>(`/work-orders/settings/priorities/${p.valueId}`, {
        label: d.label.trim(), active: d.active, rank: Number(d.rank.trim()), emergency: d.emergency,
        responseTargetMinutes: d.target.trim() ? Number(d.target.trim()) : null, clockBasis: d.clockBasis, breachAction: d.breachAction, rowVersion: p.rowVersion,
      });
      this.close();
      this.toast.show(fmt(this.s.saved, { name: saved.label }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe: Record<string, string> = {};
      for (const [k, msg] of Object.entries(x.fieldErrors())) if (FIELD_OF[k]) fe[FIELD_OF[k]] = msg;
      if (Object.keys(fe).length) this.errors.set(fe);
      else if (x.status === 412 || x.kind === 'denied') {
        // the shared banner: 412 with Reload (someone else saved first) or 403
        this.close();
        this.actionError.set(x);
      } else this.failure.set(problemDetail(x) || Object.values(x.fieldErrors())[0] || this.c.notSavedBody); // 422, 409, unavailable: entries kept
    } finally {
      this.busy.set(false);
    }
  }
}
