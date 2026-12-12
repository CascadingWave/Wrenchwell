import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { DirtyTracker } from '../../shell/dirty';
import { RestoreForm } from '../../shell/restore-form';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { INVENTORY_FORMS, ListValue, OpAttempt, PartView, UnitView, fieldErrors, inventoryLists, itemsOf, messageOf } from './parts-models';
import { prt } from './parts-strings';
import { FoodGradeDialog, foodGradeProblemText, foodGradeText, foodGradeValue, partEditBody } from './food-grade'; // Run 15 R5 (FDA-09)
import { food } from '../../core/strings/food';

type Errors = Partial<Record<'partNumber' | 'description' | 'manufacturer' | 'manufacturerPartNumber' | 'categoryId' | 'baseUnitId' | 'shelfLifeDays' | 'countTier', string>>;

/**
 * scr-prt-form (/parts/new, /parts/:id/edit; INV-01, INV-07; data-ww-form prt-form, restored after an idle timeout like the other opted-in
 * forms): part number, description, manufacturer and its part number, category (inventory category list), base unit (GET /inventory/units),
 * hazardous, shelf life and count tier. Once stock has moved (hasHistory, from the server) the part number and base unit are read-only with the
 * reason; the server refuses a change anyway (409 part_number_frozen_by_history / unit_frozen_by_history). Every save carries
 * X-Client-Operation-Id (a retry after a lost answer reuses it); an edit sends the row version (412: someone else changed it).
 * Cancel clears the form's unsaved key and its draft.
 */
@Component({
  selector: 'ww-prt-form',
  imports: [RouterLink, StateBanner, RestoreForm, FoodGradeDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.prt-row{display:flex;flex-wrap:wrap;gap:var(--ww-s3)}.prt-row > .ww-field{flex:1 1 200px}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.parts }}</li><li><a routerLink="/parts">{{ c.parts }}</a></li><li aria-current="page">{{ heading() }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ heading() }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (loadError(); as e) { <ww-state [error]="e" [what]="d.what" (retry)="load()" /> }
    @else if (ready()) {
      @let e = errors();
      <form class="ww-form ww-card" wwRestore [attr.data-ww-form]="formKey" [attr.data-ww-restore-context]="editId" [attr.aria-label]="s.formLabel"
        (submit)="$event.preventDefault(); save()" novalidate>
        @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.saveFailed }}</h2><p>{{ f }}</p></div></div> }
        @if (frozen()) { <p class="ww-hint" id="prt-frozen">{{ s.frozenHint }}</p> }
        <div class="prt-row">
          <div class="ww-field" [class.is-invalid]="!!e.partNumber"><label for="prt-number">{{ s.partNumber }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input ww-mono" id="prt-number" name="partNumber" maxlength="80" [value]="partNumber()" [readOnly]="frozen()" (input)="partNumber.set($any($event.target).value)"
              [attr.aria-invalid]="e.partNumber ? 'true' : null" [attr.aria-describedby]="describe('prt-number', !!e.partNumber, frozen())">
            <span class="ww-hint" id="prt-number-h">{{ s.partNumberHint }}</span>
            @if (e.partNumber) { <span class="ww-error" id="prt-number-e">{{ e.partNumber }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e.baseUnitId"><label for="prt-unit">{{ s.baseUnit }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="prt-unit" name="baseUnitId" [disabled]="frozen()" (change)="unit.set($any($event.target).value)"
              [attr.aria-invalid]="e.baseUnitId ? 'true' : null" [attr.aria-describedby]="describe('prt-unit', !!e.baseUnitId, frozen())">
              <option value="" [selected]="!unit()">{{ s.chooseUnit }}</option>
              @for (u of units(); track u.id) { <option [value]="u.id" [selected]="unit() === u.id">{{ u.code }} - {{ u.name }}</option> }
            </select>
            <span class="ww-hint" id="prt-unit-h">{{ s.baseUnitHint }}</span>
            @if (e.baseUnitId) { <span class="ww-error" id="prt-unit-e">{{ e.baseUnitId }}</span> }</div>
        </div>
        <div class="ww-field" [class.is-invalid]="!!e.description"><label for="prt-desc">{{ s.description }} <span class="ww-req">{{ c.req }}</span></label>
          <input class="ww-input" id="prt-desc" name="description" maxlength="220" [value]="description()" (input)="description.set($any($event.target).value)"
            [attr.aria-invalid]="e.description ? 'true' : null" [attr.aria-describedby]="e.description ? 'prt-desc-e' : null">
          @if (e.description) { <span class="ww-error" id="prt-desc-e">{{ e.description }}</span> }</div>
        <div class="prt-row">
          <div class="ww-field" [class.is-invalid]="!!e.manufacturer"><label for="prt-mfr">{{ s.manufacturer }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="prt-mfr" name="manufacturer" maxlength="140" [value]="manufacturer()" (input)="manufacturer.set($any($event.target).value)"
              [attr.aria-invalid]="e.manufacturer ? 'true' : null" [attr.aria-describedby]="e.manufacturer ? 'prt-mfr-e' : null">
            @if (e.manufacturer) { <span class="ww-error" id="prt-mfr-e">{{ e.manufacturer }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e.manufacturerPartNumber"><label for="prt-mpn">{{ s.mpn }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input ww-mono" id="prt-mpn" name="manufacturerPartNumber" maxlength="80" [value]="mpn()" (input)="mpn.set($any($event.target).value)"
              [attr.aria-invalid]="e.manufacturerPartNumber ? 'true' : null" [attr.aria-describedby]="e.manufacturerPartNumber ? 'prt-mpn-e' : null">
            @if (e.manufacturerPartNumber) { <span class="ww-error" id="prt-mpn-e">{{ e.manufacturerPartNumber }}</span> }</div>
        </div>
        <div class="prt-row">
          <div class="ww-field" [class.is-invalid]="!!e.categoryId"><label for="prt-cat">{{ s.category }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="prt-cat" name="categoryId" (change)="category.set($any($event.target).value)"
              [attr.aria-invalid]="e.categoryId ? 'true' : null" [attr.aria-describedby]="e.categoryId ? 'prt-cat-e' : null">
              <option value="" [selected]="!category()">{{ s.noCategory }}</option>
              @for (v of categories(); track v.id) { <option [value]="v.id" [selected]="category() === v.id">{{ v.label }}</option> }
            </select>
            @if (e.categoryId) { <span class="ww-error" id="prt-cat-e">{{ e.categoryId }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e.shelfLifeDays"><label for="prt-shelf">{{ s.shelfLife }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="prt-shelf" name="shelfLifeDays" inputmode="numeric" [value]="shelfLife()" (input)="shelfLife.set($any($event.target).value)"
              [attr.aria-invalid]="e.shelfLifeDays ? 'true' : null" [attr.aria-describedby]="e.shelfLifeDays ? 'prt-shelf-h prt-shelf-e' : 'prt-shelf-h'">
            <span class="ww-hint" id="prt-shelf-h">{{ s.shelfLifeHint }}</span>
            @if (e.shelfLifeDays) { <span class="ww-error" id="prt-shelf-e">{{ e.shelfLifeDays }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e.countTier"><label for="prt-tier">{{ s.countTier }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="prt-tier" name="countTier" (change)="tier.set($any($event.target).value)"
              [attr.aria-invalid]="e.countTier ? 'true' : null" [attr.aria-describedby]="e.countTier ? 'prt-tier-e' : null">
              <option value="" [selected]="!tier()">{{ s.countTierAuto }}</option>
              @for (b of bands; track b) { <option [value]="b" [selected]="tier() === b">{{ b }}</option> }
            </select>
            @if (e.countTier) { <span class="ww-error" id="prt-tier-e">{{ e.countTier }}</span> }</div>
        </div>
        <!-- Run 9 R6 (AM-18-AC3, RS-19): a plain part attribute; "Not recorded" keeps null (a part check warns on it).
             Run 15 R5 (FDA-09): on an edit the value is read-only here and changed with "Change food grade" (a reason; its own route) -->
        @if (part(); as pv) {
          <div class="ww-field" data-testid="prt-food-edit"><p><strong>Food-grade:</strong> {{ foodGradeText(pv.foodGrade) }}</p>
            <span class="ww-hint" id="prt-food-h">{{ fg.editHint }}</span></div>
        } @else {
        <div class="ww-field"><label for="prt-food">Food-grade <span class="ww-req">{{ c.opt }}</span></label>
          <select class="ww-select" id="prt-food" name="foodGrade" (change)="foodGrade.set($any($event.target).value)" aria-describedby="prt-food-h">
            <option value="" [selected]="foodGrade() === ''">Not recorded</option>
            <option value="true" [selected]="foodGrade() === 'true'">Yes</option>
            <option value="false" [selected]="foodGrade() === 'false'">No</option>
          </select>
          <span class="ww-hint" id="prt-food-h">Whether the part is food grade. A pack's part check can warn when a part goes to food-contact equipment or storage.</span></div>
        }
        <div class="ww-field"><label class="ww-check" for="prt-haz"><input type="checkbox" id="prt-haz" name="hazardous" [checked]="hazardous()" (change)="hazardous.set($any($event.target).checked)"
          aria-describedby="prt-haz-h"> {{ s.hazardous }}</label><span class="ww-hint" id="prt-haz-h">{{ s.hazardousHint }}</span></div>
        <div class="ww-formfoot">
          <button type="button" class="ww-btn" (click)="cancel()">{{ c.cancel }}</button>
          <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.save }}</button>
        </div>
      </form>
      <!-- Run 15 R5 (FDA-09): outside the part form (its own form, its own reason; never a draft of the part form) -->
      @if (part(); as pv) { <section class="ww-card" [attr.aria-label]="fg.action"><ww-food-grade [part]="pv" (changed)="foodGradeChanged($event)" /></section> }
    } @else { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div> }
  `,
})
export class PrtForm implements OnInit {
  readonly s = prt.form;
  readonly c = prt.common;
  readonly d = prt.detail;
  readonly formKey = INVENTORY_FORMS.part;
  readonly bands = ['A', 'B', 'C'];
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly router = inject(Router);
  private readonly toast = inject(Toast);
  private readonly dirty = inject(DirtyTracker);
  private readonly title = inject(Title);
  readonly editId = inject(ActivatedRoute).snapshot.paramMap.get('id');
  private readonly attempt = new OpAttempt();

  readonly ready = signal(false);
  readonly loadError = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly errors = signal<Errors>({});
  readonly part = signal<PartView | null>(null);
  readonly units = signal<UnitView[]>([]);
  readonly categories = signal<ListValue[]>([]);
  readonly partNumber = signal('');
  readonly description = signal('');
  readonly manufacturer = signal('');
  readonly mpn = signal('');
  readonly category = signal('');
  readonly unit = signal('');
  readonly hazardous = signal(false);
  readonly shelfLife = signal('');
  readonly tier = signal('');
  /** '' not recorded, 'true' or 'false'. */
  readonly foodGrade = signal('');
  readonly fg = food.foodGrade;
  foodGradeText = foodGradeText;

  readonly heading = computed(() => (this.editId ? this.s.titleEdit : this.s.titleNew));
  /** From the server: stock has moved on the part (hasHistory). */
  readonly frozen = computed(() => !!this.part()?.hasHistory);

  ngOnInit(): void {
    this.title.setTitle(this.editId ? 'Edit part - Wrenchwell' : 'New part - Wrenchwell');
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    const lists = inventoryLists(this.api);
    try {
      const units = await this.api.get<unknown>('/inventory/units');
      if (this.editId) {
        const p = await this.api.get<PartView>(`/parts/${this.editId}`);
        this.part.set(p);
        this.partNumber.set(p.partNumber);
        this.description.set(p.description);
        this.manufacturer.set(p.manufacturer ?? '');
        this.mpn.set(p.manufacturerPartNumber ?? '');
        this.category.set(p.categoryId ?? '');
        this.unit.set(p.baseUnitId);
        this.hazardous.set(p.hazardous);
        this.shelfLife.set(p.shelfLifeDays === null || p.shelfLifeDays === undefined ? '' : String(p.shelfLifeDays));
        this.tier.set(p.countTier ?? '');
        this.foodGrade.set(foodGradeValue(p.foodGrade));
      }
      const list = itemsOf<UnitView>(units).filter((u) => u.active || u.id === this.unit());
      this.units.set(list);
      // Run 9 R6: the form shows once the units (and the part) are in; the optional category list fills in when it answers
      this.ready.set(true);
      void lists.then((l) => this.categories.set(l.categories));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  describe(id: string, invalid: boolean, frozen: boolean): string {
    return [`${id}-h`, invalid ? `${id}-e` : '', frozen ? 'prt-frozen' : ''].filter(Boolean).join(' ');
  }

  private validate(): Errors {
    const e: Errors = {};
    const number = this.partNumber().trim();
    if (!number) e.partNumber = this.s.partNumberRequired;
    else if (number.length > 64) e.partNumber = this.s.partNumberLong;
    const desc = this.description().trim();
    if (!desc) e.description = this.s.descriptionRequired;
    else if (desc.length > 200) e.description = this.s.descriptionLong;
    if (this.manufacturer().trim().length > 120) e.manufacturer = this.s.long120;
    if (this.mpn().trim().length > 64) e.manufacturerPartNumber = this.s.long64;
    if (!this.unit()) e.baseUnitId = this.s.unitRequired;
    const shelf = this.shelfLife().trim();
    if (shelf && (!/^\d+$/.test(shelf) || Number(shelf) < 1 || Number(shelf) > 3650)) e.shelfLifeDays = this.s.shelfLifeBad;
    return e;
  }

  /** Run 15 R5 (FDA-09): the dedicated route answered the part: keep its food grade and fresh row version (the other entries stay). */
  foodGradeChanged(p: PartView): void {
    this.part.set(p);
    this.foodGrade.set(foodGradeValue(p.foodGrade));
    this.toast.show(this.fg.saved);
  }

  cancel(): void {
    this.dirty.clear(this.formKey);
    void this.router.navigate(this.editId ? ['/parts', this.editId] : ['/parts']);
  }

  async save(): Promise<void> {
    if (this.busy()) return;
    this.failure.set(null);
    const e = this.validate();
    this.errors.set(e);
    if (Object.keys(e).length) {
      setTimeout(() => (document.querySelector(`form[data-ww-form="${this.formKey}"] [aria-invalid="true"]`) as HTMLElement | null)?.focus());
      return;
    }
    const shelf = this.shelfLife().trim();
    const body = partEditBody({
      partNumber: this.partNumber().trim(), description: this.description().trim(), manufacturer: this.manufacturer().trim() || null,
      manufacturerPartNumber: this.mpn().trim() || null, categoryId: this.category() || null, baseUnitId: this.unit(), hazardous: this.hazardous(),
      shelfLifeDays: shelf ? Number(shelf) : null, countTier: this.tier() || null,
      foodGrade: this.foodGrade() === 'true' ? true : this.foodGrade() === 'false' ? false : null, rowVersion: this.editId ? this.part()?.rowVersion ?? null : null,
    }, !!this.editId); // Run 15 R5 (FDA-09): an edit leaves foodGrade out
    this.busy.set(true);
    try {
      const id = this.attempt.op(body);
      const saved = this.editId ? await this.op.put<PartView>(`/parts/${this.editId}`, body, id) : await this.op.post<PartView>('/parts', body, id);
      this.attempt.done();
      this.dirty.clear(this.formKey);
      this.toast.show(fmt(this.editId ? this.s.saved : this.s.created, { number: saved.partNumber }));
      await this.router.navigate(['/parts', saved.id]);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x) as Errors;
      if (Object.keys(fe).length) this.errors.set(fe);
      else if (x.status === 412) this.failure.set(this.s.conflict);
      else if (x.status === 0 || x.status >= 500) this.failure.set(`${messageOf(x, this.s.saveFailed)} ${this.c.retryLost}`);
      else this.failure.set(foodGradeProblemText(x) ?? messageOf(x, this.s.saveFailed));
    } finally {
      this.busy.set(false);
    }
  }
}
