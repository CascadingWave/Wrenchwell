import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api } from '../../core/api';
import { Saved } from '../../shell/feedback';
import { OperationIds, sentence } from '../identity/r4-models';

/** Run 9 R6 (PEN-46) words of the Part checks page (lazy chunk only; the initial bundle has no room). */
const PC = {
  title: 'Part checks', intro: 'Pack checks that warn when a part goes to equipment or storage carrying an asset flag (for example a part that is not food grade going to food-contact equipment). A warning asks for a reason; it never blocks.',
  parts: 'Parts', add: 'Add part check', retire: 'Retire', retireName: 'Retire part check {flag}', pack: 'Pack code', attribute: 'Part attribute', attributes: { food_grade: 'Food-grade' } as Record<string, string>,
  required: 'Required value', yes: 'Yes', no: 'No', flag: 'Asset flag code', flagHint: 'The flag code of a registered pack, for example food_contact.', appliesTo: 'Applies to',
  targets: { asset: 'Asset', storeroom: 'Storeroom' } as Record<string, string>, events: 'On', eventNames: { issue: 'Issue', receipt: 'Receipt' } as Record<string, string>,
  message: 'Message', reason: 'Reason', state: 'State', active: 'Active', retired: 'Retired', save: 'Save', cancel: 'Cancel', req: 'Required', opt: 'Optional',
  none: 'No part checks yet.', loading: 'Loading part checks...', loadFailed: 'The part checks could not be loaded.', failed: 'The change was not saved. Try again.',
  saved: 'Part check saved.', retiredDone: 'Part check retired.', reasonRequired: 'Give a reason of at least 3 characters.', fieldsRequired: 'Give the pack code, the flag code, at least one event and the message.',
};
const fill = (t: string, v: Record<string, string>) => t.replace(/\{(\w+)\}/g, (_, k) => v[k] ?? '');

export interface PartCheck {
  id: string; packCode: string; partAttribute: string; requiredValue: boolean; targetFlagCode: string; appliesTo: string; onEvents: string[]; message: string; active: boolean;
  retiredAt: string | null; rowVersion: number;
}

/**
 * scr-prt-checks (/parts/checks; PEN-46, T7; inventory.administer, organization-wide): the part flag checks (flag code, applies to, events,
 * message), "Add part check" (POST) and Retire with a reason (POST .../retire). No delete: a check retires.
 */
@Component({
  selector: 'ww-prt-checks',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/parts">{{ s.parts }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" (click)="openAdd()">{{ s.add }}</button></div></div>
    @if (failure()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ failure() }}</p></div> }
    @if (adding()) {
      <form class="ww-form ww-card" data-ww-form="part-check" [attr.aria-label]="s.add" (submit)="$event.preventDefault(); save()" novalidate>
        <h2>{{ s.add }}</h2>
        <div class="ww-grid2">
          <div class="ww-field"><label for="pc-pack">{{ s.pack }} <span class="ww-req">{{ s.req }}</span></label>
            <input class="ww-input ww-mono" id="pc-pack" name="pc-pack" maxlength="80" [value]="packCode()" (input)="packCode.set($any($event.target).value)" /></div>
          <div class="ww-field"><label for="pc-attr">{{ s.attribute }} <span class="ww-req">{{ s.req }}</span></label>
            <select class="ww-select" id="pc-attr" name="pc-attr"><option value="food_grade" selected>{{ s.attributes['food_grade'] }}</option></select></div>
          <div class="ww-field"><label for="pc-val">{{ s.required }} <span class="ww-req">{{ s.req }}</span></label>
            <select class="ww-select" id="pc-val" name="pc-val" (change)="requiredValue.set($any($event.target).value === 'true')">
              <option value="true" [selected]="requiredValue()">{{ s.yes }}</option><option value="false" [selected]="!requiredValue()">{{ s.no }}</option></select></div>
          <div class="ww-field"><label for="pc-flag">{{ s.flag }} <span class="ww-req">{{ s.req }}</span></label>
            <input class="ww-input ww-mono" id="pc-flag" name="pc-flag" maxlength="80" [value]="flag()" (input)="flag.set($any($event.target).value)" aria-describedby="pc-flag-h" />
            <span class="ww-hint" id="pc-flag-h">{{ s.flagHint }}</span></div>
          <div class="ww-field"><label for="pc-to">{{ s.appliesTo }} <span class="ww-req">{{ s.req }}</span></label>
            <select class="ww-select" id="pc-to" name="pc-to" (change)="appliesTo.set($any($event.target).value)">
              @for (k of targetKinds; track k) { <option [value]="k" [selected]="appliesTo() === k">{{ s.targets[k] }}</option> }</select></div>
          <fieldset class="ww-fieldset"><legend>{{ s.events }} <span class="ww-req">{{ s.req }}</span></legend>
            @for (ev of eventKinds; track ev) {
              <div class="ww-check"><input type="checkbox" [id]="'pc-ev-' + ev" [checked]="events().includes(ev)" (change)="toggle(ev, $any($event.target).checked)" /><label [for]="'pc-ev-' + ev">{{ s.eventNames[ev] }}</label></div>
            }</fieldset>
        </div>
        <div class="ww-field"><label for="pc-msg">{{ s.message }} <span class="ww-req">{{ s.req }}</span></label>
          <textarea class="ww-textarea" id="pc-msg" name="pc-msg" maxlength="500" [value]="message()" (input)="message.set($any($event.target).value)"></textarea></div>
        @if (formFailure()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ formFailure() }}</p></div> }
        <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.save }}</button>
          <button type="button" class="ww-btn" (click)="adding.set(false)">{{ s.cancel }}</button></div>
      </form>
    }
    <div class="ww-card">
      @if (items(); as list) {
        @if (list.length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.title }}</caption>
            <thead><tr><th scope="col">{{ s.flag }}</th><th scope="col">{{ s.attribute }}</th><th scope="col">{{ s.appliesTo }}</th><th scope="col">{{ s.events }}</th>
              <th scope="col">{{ s.message }}</th><th scope="col">{{ s.state }}</th><th scope="col"><span class="ww-sr">{{ s.retire }}</span></th></tr></thead>
            <tbody>@for (c of list; track c.id) {
              <tr><td class="ww-mono">{{ c.targetFlagCode }}</td><td>{{ attrText(c) }}</td><td>{{ s.targets[c.appliesTo] ?? c.appliesTo }}</td><td>{{ eventsText(c) }}</td>
                <td>{{ c.message }}</td><td>{{ c.retiredAt || !c.active ? s.retired : s.active }} <span class="ww-hint">{{ c.packCode }}</span></td>
                <td>@if (c.active && !c.retiredAt) {
                  <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="retireName(c)" (click)="startRetire(c)">{{ s.retire }}</button>
                }
                @if (retiring() === c.id) {
                  <form class="ww-form" data-ww-form="part-check-retire" [attr.aria-label]="retireName(c)" (submit)="$event.preventDefault(); retire(c)" novalidate>
                    <div class="ww-field" [class.is-invalid]="!!reasonError()"><label for="pc-rr">{{ s.reason }} <span class="ww-req">{{ s.req }}</span></label>
                      <input class="ww-input" id="pc-rr" name="pc-rr" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)" aria-describedby="pc-rr-e" />
                      @if (reasonError()) { <span class="ww-error" id="pc-rr-e">{{ reasonError() }}</span> }</div>
                    <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="retiring.set(null)">{{ s.cancel }}</button>
                      <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.retire }}</button></div>
                  </form>
                }</td></tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ s.none }}</p> }
      } @else { <div class="ww-loading" role="status">{{ s.loading }}</div> }
    </div>
  `,
})
export class PrtChecks implements OnInit {
  readonly s = PC;
  readonly targetKinds = ['asset', 'storeroom'];
  readonly eventKinds = ['issue', 'receipt'];
  private readonly api = inject(Api);
  private readonly saved = inject(Saved);
  private readonly ops = new OperationIds();
  readonly items = signal<PartCheck[] | null>(null);
  readonly failure = signal<string | null>(null);
  readonly formFailure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly adding = signal(false);
  readonly retiring = signal<string | null>(null);
  readonly reason = signal('');
  readonly reasonError = signal<string | null>(null);
  readonly packCode = signal('');
  readonly requiredValue = signal(true);
  readonly flag = signal('');
  readonly appliesTo = signal('asset');
  readonly events = signal<string[]>(['issue']);
  readonly message = signal('');

  retireName = (c: PartCheck) => fill(PC.retireName, { flag: c.targetFlagCode });
  attrText = (c: PartCheck) => `${PC.attributes[c.partAttribute] ?? c.partAttribute}: ${c.requiredValue ? PC.yes : PC.no}`;
  eventsText = (c: PartCheck) => (c.onEvents ?? []).map((e) => PC.eventNames[e] ?? e).join(', ');

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    try {
      const r = await this.api.get<{ items?: PartCheck[] }>('/inventory/part-checks');
      this.items.set(r?.items ?? []);
      this.failure.set(null);
    } catch (x) {
      this.items.set(this.items() ?? []);
      this.failure.set(sentence(x, PC.loadFailed));
    }
  }

  toggle(ev: string, on: boolean): void {
    this.events.update((l) => (on ? [...l.filter((x) => x !== ev), ev] : l.filter((x) => x !== ev)));
  }

  openAdd(): void {
    this.packCode.set('');
    this.requiredValue.set(true);
    this.flag.set('');
    this.appliesTo.set('asset');
    this.events.set(['issue']);
    this.message.set('');
    this.formFailure.set(null);
    this.adding.set(true);
  }

  async save(): Promise<void> {
    if (this.busy()) return;
    if (!this.packCode().trim() || !this.flag().trim() || !this.events().length || !this.message().trim()) {
      this.formFailure.set(PC.fieldsRequired);
      return;
    }
    const body = {
      packCode: this.packCode().trim(), partAttribute: 'food_grade', requiredValue: this.requiredValue(), targetFlagCode: this.flag().trim(), appliesTo: this.appliesTo(),
      onEvents: this.events(), message: this.message().trim(),
    };
    this.busy.set(true);
    this.formFailure.set(null);
    try {
      await this.ops.run('part-check', (h) => this.api.post('/inventory/part-checks', body, h));
      this.adding.set(false);
      this.saved.saved(PC.saved);
      await this.load();
    } catch (x) {
      this.formFailure.set(sentence(x, PC.failed));
    } finally {
      this.busy.set(false);
    }
  }

  startRetire(c: PartCheck): void {
    this.reason.set('');
    this.reasonError.set(null);
    this.retiring.set(c.id);
  }

  async retire(c: PartCheck): Promise<void> {
    if (this.busy()) return;
    if (this.reason().trim().length < 3) {
      this.reasonError.set(PC.reasonRequired);
      return;
    }
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.api.post(`/inventory/part-checks/${c.id}/retire`, { reason: this.reason().trim() });
      this.retiring.set(null);
      this.saved.saved(PC.retiredDone);
      await this.load();
    } catch (x) {
      this.failure.set(sentence(x, PC.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
