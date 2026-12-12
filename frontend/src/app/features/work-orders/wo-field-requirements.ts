import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { wo2 } from '../../core/strings/work-orders-r2b';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { WOM_FIELD_REQ_FORM } from './form-keys';
import { CustomFieldRequirement, LookupCustomField, WorkOrderLookups, problemDetail } from './models';

export const REQUIRED_AT = ['create', 'start', 'closeout'] as const;

interface ReqDraft {
  definitionId: string;
  typeId: string;
  requiredAt: string;
}

/**
 * The custom field requirements per work order type (WOM-40 AC3, F38; a section of scr-wom-type-list). A row says that a
 * type requires a field when the order is added, before work starts or at closeout (the default). Read with
 * work_orders.view; changed with work_orders.administer through PUT of the whole list (GET/PUT
 * /work-orders/settings/custom-field-requirements). The fields and types come from GET /work-orders/lookups.
 */
@Component({
  selector: 'ww-wo-field-requirements',
  imports: [StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host { display: block; margin-top: var(--ww-s5); }
    .ww-wfr-row { display: flex; flex-wrap: wrap; gap: var(--ww-s3); align-items: flex-end; }
    .ww-wfr-row .ww-field { flex: 1 1 180px; min-width: 0; }
  `],
  template: `
    <section aria-labelledby="wfr-h">
      <h2 id="wfr-h">{{ s.title }}</h2>
      <p class="ww-sub">{{ s.intro }}</p>
      @if (!canAdmin) { <p><span class="ww-chip ww-chip--info">{{ s.readOnly }}</span></p> }
      @if (loadError(); as e) {
        <ww-state [error]="e" [what]="s.what" (retry)="load()" />
      } @else if (loading()) {
        <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
      } @else {
        @if (failure(); as f) {
          <div class="ww-banner ww-banner--error" role="alert" id="wfr-fail" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
            <div><h2>{{ s.errorTitle }}</h2><p>{{ f }}</p></div></div>
        }
        @if (rows().length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
            <thead><tr><th scope="col">{{ s.colField }}</th><th scope="col">{{ s.colType }}</th><th scope="col">{{ s.colAt }}</th>
              @if (canAdmin) { <th scope="col"><span class="ww-sr">{{ s.colActions }}</span></th> }</tr></thead>
            <tbody>@for (r of rows(); track r.definitionId + r.typeId) {
              <tr><td>{{ fieldName(r) }}</td><td>{{ typeName(r) }}</td><td>{{ atText(r.requiredAt) }}</td>
                @if (canAdmin) { <td><button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" [attr.aria-label]="removeName(r)" (click)="remove(r)">{{ s.remove }}</button></td> }</tr>
            }</tbody></table></div>
        } @else { <p>{{ s.none }}</p> }
        @if (canAdmin) {
          @if (!fields().length) { <p class="ww-hint">{{ s.noFields }}</p> }
          @else {
            @let e = errors();
            <form class="ww-form ww-card" [attr.data-ww-form]="formKey" [attr.aria-label]="s.add" (submit)="$event.preventDefault(); add()" novalidate>
              <div class="ww-wfr-row">
                <div class="ww-field" [class.is-invalid]="e['field']"><label for="wfr-f">{{ s.field }} <span class="ww-req">(required)</span></label>
                  <select class="ww-select" id="wfr-f" name="wfr-f" (change)="set('definitionId', $any($event.target).value)" [attr.aria-invalid]="e['field'] ? 'true' : null" [attr.aria-describedby]="e['field'] ? 'wfr-f-e' : null">
                    <option value="" [selected]="!d().definitionId">{{ s.chooseField }}</option>
                    @for (f of fields(); track f.id) { <option [value]="f.id" [selected]="f.id === d().definitionId">{{ f.label }}</option> }
                  </select>
                  @if (e['field']) { <span class="ww-error" id="wfr-f-e">{{ e['field'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="e['type']"><label for="wfr-t">{{ s.type }} <span class="ww-req">(required)</span></label>
                  <select class="ww-select" id="wfr-t" name="wfr-t" (change)="set('typeId', $any($event.target).value)" [attr.aria-invalid]="e['type'] ? 'true' : null" [attr.aria-describedby]="e['type'] ? 'wfr-t-e' : null">
                    <option value="" [selected]="!d().typeId">{{ s.chooseType }}</option>
                    @for (t of types(); track t.valueId) { <option [value]="t.valueId" [selected]="t.valueId === d().typeId">{{ t.label }}</option> }
                  </select>
                  @if (e['type']) { <span class="ww-error" id="wfr-t-e">{{ e['type'] }}</span> }</div>
                <div class="ww-field"><label for="wfr-a">{{ s.at }}</label>
                  <select class="ww-select" id="wfr-a" name="wfr-a" aria-describedby="wfr-a-h" (change)="set('requiredAt', $any($event.target).value)">
                    @for (a of points; track a) { <option [value]="a" [selected]="a === d().requiredAt">{{ atText(a) }}</option> }
                  </select>
                  <span class="ww-hint" id="wfr-a-h">{{ s.atHint }}</span></div>
                <button class="ww-btn" type="submit" [disabled]="busy()">{{ s.add }}</button>
              </div>
            </form>
          }
        }
      }
    </section>
  `,
})
export class WoFieldRequirements implements OnInit {
  readonly s = wo2.req;
  readonly formKey = WOM_FIELD_REQ_FORM;
  readonly points = REQUIRED_AT;
  private readonly api = inject(Api);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  readonly canAdmin = inject(Session).can('work_orders.administer');

  readonly loading = signal(true);
  readonly loadError = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly rows = signal<CustomFieldRequirement[]>([]);
  readonly fields = signal<LookupCustomField[]>([]);
  readonly types = signal<{ valueId: string; label: string }[]>([]);
  readonly d = signal<ReqDraft>({ definitionId: '', typeId: '', requiredAt: 'closeout' });
  readonly errors = signal<Record<string, string>>({});

  private readonly fieldLabels = computed(() => new Map(this.fields().map((f) => [f.id, f.label])));
  private readonly typeLabels = computed(() => new Map(this.types().map((t) => [t.valueId, t.label])));
  fieldName = (r: CustomFieldRequirement) => r.label ?? this.fieldLabels().get(r.definitionId) ?? r.definitionId;
  typeName = (r: CustomFieldRequirement) => r.typeLabel ?? this.typeLabels().get(r.typeId) ?? r.typeId;
  atText = (a: string) => this.s.atLabels[a] ?? a;
  removeName = (r: CustomFieldRequirement) => fmt(this.s.removeName, { field: this.fieldName(r), type: this.typeName(r) });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.loadError.set(null);
    try {
      const [list, lk] = await Promise.all([
        this.api.get<CustomFieldRequirement[] | { items?: CustomFieldRequirement[]; requirements?: CustomFieldRequirement[] }>('/work-orders/settings/custom-field-requirements'),
        this.api.get<WorkOrderLookups>('/work-orders/lookups'),
      ]);
      this.rows.set(Array.isArray(list) ? list : (list.items ?? list.requirements ?? []));
      this.fields.set([...(lk.customFields ?? [])].sort((a, b) => a.label.localeCompare(b.label)));
      this.types.set(lk.types.map((t) => ({ valueId: t.valueId, label: t.label })));
    } catch (x) {
      this.loadError.set(x as ApiError);
    } finally {
      this.loading.set(false);
    }
  }

  set<K extends keyof ReqDraft>(key: K, value: string): void {
    this.d.update((d) => ({ ...d, [key]: value }));
  }

  async add(): Promise<void> {
    if (this.busy()) return;
    const d = this.d();
    const e: Record<string, string> = {};
    if (!d.definitionId) e['field'] = this.s.fieldRequired;
    if (!d.typeId) e['type'] = this.s.typeRequired;
    else if (d.definitionId && this.rows().some((r) => r.definitionId === d.definitionId && r.typeId === d.typeId)) e['field'] = this.s.dup;
    this.errors.set(e);
    if (Object.keys(e).length) {
      setTimeout(() => document.getElementById(e['field'] ? 'wfr-f' : 'wfr-t')?.focus());
      return;
    }
    if (await this.put([...this.rows(), { definitionId: d.definitionId, typeId: d.typeId, requiredAt: d.requiredAt }])) {
      this.d.set({ definitionId: '', typeId: '', requiredAt: 'closeout' });
      this.dirty.clear(this.formKey);
    }
  }

  async remove(r: CustomFieldRequirement): Promise<void> {
    if (this.busy()) return;
    await this.put(this.rows().filter((x) => !(x.definitionId === r.definitionId && x.typeId === r.typeId)));
  }

  /** PUT of the whole list; the answer (or a fresh GET) replaces the rows. */
  private async put(list: CustomFieldRequirement[]): Promise<boolean> {
    this.busy.set(true);
    this.failure.set(null);
    try {
      const body = { requirements: list.map((r) => ({ definitionId: r.definitionId, typeId: r.typeId, requiredAt: r.requiredAt })) };
      const res = await this.api.put<CustomFieldRequirement[] | { items?: CustomFieldRequirement[]; requirements?: CustomFieldRequirement[] } | null>(
        '/work-orders/settings/custom-field-requirements', body);
      const next = Array.isArray(res) ? res : (res?.items ?? res?.requirements ?? null);
      this.rows.set(next ?? list);
      this.toast.show(this.s.updated);
      return true;
    } catch (x) {
      this.failure.set(problemDetail(x) || this.s.errorTitle);
      setTimeout(() => document.getElementById('wfr-fail')?.focus());
      return false;
    } finally {
      this.busy.set(false);
    }
  }
}
