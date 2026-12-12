import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError, Page } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { cus } from '../../core/strings/custody';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { ConfirmData, ConfirmDialog, StateBanner } from '../../shell/ui';
import { CUSTODY_CHECKOUT_FORM } from './custody-forms';
import {
  CustodyConditionView, CustodyLookupView, CustodyRecordView, FIELD_CODES, dueInstant, problemCode, siteDay,
} from './custody-models';
import { statusText } from './models';

/** Run 12 R4 (SAF-36-AC3): one qualification warning of the holder (the body of 409 qualification_warning). */
export interface CheckOutWarning {
  userId?: string;
  typeName: string;
  status: string;
  expiresOn?: string | null;
  message?: string | null;
}

/** The warnings of a 409 qualification_warning answer (an empty list for any other answer). */
export function checkOutWarnings(x: unknown): CheckOutWarning[] {
  if (!(x instanceof ApiError) || x.status !== 409 || problemCode(x) !== 'qualification_warning') return [];
  const w = (x.body as { warnings?: unknown } | null)?.warnings;
  return Array.isArray(w) ? (w as CheckOutWarning[]) : [];
}

/** A warning in words: the server's own sentence, else one built from the type, status and date. */
export function checkOutWarningText(w: CheckOutWarning, holder: string): string {
  if (w.message) return w.message;
  return w.status === 'expired' && w.expiresOn
    ? fmt(cus.checkout.warnExpired, { holder, type: w.typeName, date: w.expiresOn })
    : fmt(cus.checkout.warnMissing, { holder, type: w.typeName });
}

interface Person {
  id: string;
  name: string;
}

/**
 * scr-ast-custody-checkout (SCR-AST-020, AST-30 / INV-29): the label scan landing and the check-out form. The scan
 * (?code=<short code>) or ?asset=<id> opens it with the asset, holder = me, the default due-back and condition Good
 * filled, so one tap on Check out completes it. Refusals (already out, not portable, unavailable) say why.
 */
@Component({
  selector: 'ww-custody-checkout',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/assets">{{ s.crumbAssets }}</a></li>
      <li><a routerLink="/assets/custody">{{ s.crumbCustody }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') {
        <div class="ww-empty"><h2>{{ c.notFoundTitle }}</h2><p>{{ c.notFoundBody }}</p></div>
      } @else if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      } @else {
        <ww-state [error]="e" [what]="s.what" [unavailableTitle]="c.unavailableTitle" [unavailableBody]="c.unavailableBody" (retry)="load()" />
      }
    } @else if (missing()) {
      <div class="ww-empty"><h2>{{ s.title }}</h2><p>{{ s.needAsset }}</p></div>
    } @else if (lookup(); as lk) {
      @if (refusal(); as r) {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ r.title }}</h2><p>{{ r.body }}</p>
            <div class="ww-actions"><a class="ww-btn" [routerLink]="['/assets', lk.asset.id]">{{ c.openCustody }}</a></div></div></div>
      }
      @if (failure(); as f) {
        <div class="ww-banner ww-banner--error" role="alert" id="out-fail" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ f.title }}</h2><p>{{ f.body }}</p></div></div>
      }
      @if (summary()) {
        <div class="ww-banner ww-banner--error" role="alert" id="sum-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ summary() }}</h2><p>{{ c.fixBelow }}</p></div></div>
      }
      @let e = errors();
      <form class="ww-form" [attr.data-ww-form]="formKey" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); submit(lk)" novalidate>
        <div class="ww-field"><label for="aa">{{ c.asset }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="aa" name="aa" disabled aria-describedby="aa-h aa-p"><option selected>{{ assetText(lk) }}</option></select>
          <span class="ww-hint" id="aa-h">{{ assetHint(lk) }}</span>
          <span class="ww-hint" id="aa-p">{{ c.consumables }}</span></div>
        <div class="ww-field" [class.is-invalid]="e['holder']"><label for="ah">{{ c.holder }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="ah" name="ah" [disabled]="locked() || !lk.canCheckOutForOthers || people().length < 2" [attr.aria-invalid]="!!e['holder']" aria-describedby="ah-h ah-e"
            (change)="holder.set($any($event.target).value)">
            @for (p of people(); track p.id) { <option [value]="p.id" [selected]="p.id === holder()">{{ p.name }}</option> }
          </select>
          <span class="ww-hint" id="ah-h">{{ lk.canCheckOutForOthers ? s.holderHint : s.holderSelfOnly }}</span>
          @if (e['holder']) { <span class="ww-error" id="ah-e">{{ e['holder'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="e['due']"><label for="ad">{{ c.dueBack }} <span class="ww-req">{{ c.req }}</span></label>
          <input class="ww-input" id="ad" name="ad" type="date" [value]="due()" [disabled]="locked()" [attr.aria-invalid]="!!e['due']" aria-describedby="ad-h ad-e"
            (input)="due.set($any($event.target).value)" (change)="due.set($any($event.target).value)" />
          <span class="ww-hint" id="ad-h">{{ dueHint(lk) }}</span>
          @if (e['due']) { <span class="ww-error" id="ad-e">{{ e['due'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="e['condition']"><label for="ac">{{ c.conditionNow }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="ac" name="ac" [disabled]="locked()" [attr.aria-invalid]="!!e['condition']" aria-describedby="ac-h ac-e"
            (change)="condition.set($any($event.target).value)">
            <option value="" [selected]="!condition()">{{ c.conditionPlaceholder }}</option>
            @for (v of conditions(); track v.code) { <option [value]="v.code" [selected]="v.code === condition()">{{ v.label }}</option> }
          </select>
          <span class="ww-hint" id="ac-h">{{ s.conditionHint }}</span>
          @if (e['condition']) { <span class="ww-error" id="ac-e">{{ e['condition'] }}</span> }</div>
        <div class="ww-field"><label for="an">{{ c.notes }} <span class="ww-muted">{{ c.opt }}</span></label>
          <textarea class="ww-textarea" id="an" name="an" rows="4" maxlength="1000" [value]="note()" [disabled]="locked()" (input)="note.set($any($event.target).value)"></textarea></div>
        @if (busy()) { <div role="status" class="ww-loading">{{ s.saving }}</div> }
        <div class="ww-formfoot">
          <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy() || locked()">{{ s.submit }}</button>
          <button class="ww-btn" type="button" (click)="cancel()">{{ c.cancel }}</button>
        </div>
      </form>
    } @else {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ c.loading }}</div>
    }
  `,
})
export class CustodyCheckOutPage implements OnInit {
  readonly s = cus.checkout;
  readonly c = cus.common;
  readonly formKey = CUSTODY_CHECKOUT_FORM;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  private readonly dialog = inject(MatDialog);

  readonly lookup = signal<CustodyLookupView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly missing = signal(false);
  readonly conditions = signal<CustodyConditionView[]>([]);
  readonly people = signal<Person[]>([]);
  readonly holder = signal('');
  readonly due = signal('');
  readonly condition = signal('');
  readonly note = signal('');
  readonly busy = signal(false);
  readonly errors = signal<Record<string, string>>({});
  readonly summary = signal<string | null>(null);
  readonly failure = signal<{ title: string; body: string } | null>(null);
  /** A refusal learned from the server on submit (the race lost); the lookup answer itself gives the first one. */
  readonly conflict = signal<{ title: string; body: string } | null>(null);
  private asset: string | null = null;

  /** The form stays visible but frozen while the asset cannot be checked out. */
  locked = () => !this.lookup()?.available || !!this.conflict();
  assetText = (lk: CustodyLookupView) => `${lk.asset.shortCode} ${lk.asset.name}`;
  assetHint = (lk: CustodyLookupView) => `${lk.asset.className}, ${lk.asset.locationName}`;
  dueHint = (lk: CustodyLookupView) => fmt(this.s.dueHint, { zone: lk.asset.siteTimeZone });

  /** The refusal banner: from the lookup (reason) or from a lost race at submit. */
  refusal = (): { title: string; body: string } | null => {
    const lk = this.lookup();
    if (!lk) return null;
    if (this.conflict()) return this.conflict();
    if (lk.available) return null;
    const asset = lk.asset.shortCode;
    switch (lk.reason) {
      case 'custody_already_out': {
        const r = lk.openRecord;
        const since = r ? siteDay(r.checkedOutAt, r.siteTimeZone) : this.c.dash;
        return {
          title: this.s.alreadyTitle,
          body: r?.holderName ? fmt(this.s.alreadyBody, { holder: r.holderName, asset, since }) : fmt(this.s.alreadyBodyNoName, { asset, since }),
        };
      }
      case 'custody_not_portable':
        return { title: this.s.notPortableTitle, body: fmt(this.s.notPortableBody, { class: lk.asset.className }) };
      default: {
        const status = statusText(lk.asset.status).toLowerCase();
        return { title: fmt(this.s.unavailableTitle, { status }), body: fmt(this.s.unavailableBody, { asset, status }) };
      }
    }
  };

  ngOnInit(): void {
    this.route.queryParamMap.subscribe((q) => {
      this.asset = q.get('asset');
      this.missing.set(false);
      void this.load(q.get('code'));
    });
  }

  load(code: string | null = this.route.snapshot.queryParamMap.get('code')): Promise<void> {
    return this.loadFor(code);
  }

  private async loadFor(code: string | null): Promise<void> {
    this.loadError.set(null);
    this.lookup.set(null);
    this.conflict.set(null);
    this.failure.set(null);
    if (!code && !this.asset) {
      this.missing.set(true);
      return;
    }
    try {
      const lk = await this.api.get<CustodyLookupView>('/custody/lookup', code ? { code } : { assetId: this.asset });
      const me = this.session.me()?.user;
      this.people.set(me ? [{ id: me.id, name: me.name }] : []);
      this.holder.set(me?.id ?? '');
      this.due.set(siteDay(lk.defaultDueBackAt, lk.asset.siteTimeZone));
      this.lookup.set(lk);
      void this.loadConditions();
      if (lk.canCheckOutForOthers) void this.loadPeople();
      setTimeout(() => document.getElementById('page-h')?.focus());
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  private async loadConditions(): Promise<void> {
    try {
      const list = await this.api.get<CustodyConditionView[]>('/custody/conditions');
      this.conditions.set(list);
      // Condition now defaults to Good (spec 8)
      if (!this.condition()) this.condition.set(list.find((v) => v.code === 'good')?.code ?? '');
    } catch {
      this.conditions.set([]);
    }
  }

  /** Other people to check out for (custody edit only). Needs the user list; without it the holder stays me. */
  private async loadPeople(): Promise<void> {
    try {
      const page = await this.api.get<Page<{ id: string; fullName: string }>>('/users', { pageSize: 100, status: 'active' });
      const me = this.session.me()?.user;
      const others = page.items.filter((u) => u.id !== me?.id).map((u) => ({ id: u.id, name: u.fullName }));
      this.people.set([...(me ? [{ id: me.id, name: me.name }] : []), ...others]);
    } catch {
      // the list is a convenience; checking out for myself still works
    }
  }

  /** acknowledgmentReason: Run 12 R4 (SAF-36-AC3) the reason given in the qualification warning dialog, sent with the second attempt. */
  async submit(lk: CustodyLookupView, acknowledgmentReason: string | null = null): Promise<void> {
    if (this.locked() || this.busy()) return;
    this.failure.set(null);
    const errs: Record<string, string> = {};
    const dueAt = dueInstant(this.due(), lk.defaultDueBackAt, lk.asset.siteTimeZone);
    if (!dueAt) errs['due'] = this.c.dueRequired;
    if (!this.condition()) errs['condition'] = this.c.conditionRequired;
    if (this.showErrors(errs)) return;
    const me = this.session.me()?.user.id;
    this.busy.set(true);
    try {
      const rec = await this.api.post<CustodyRecordView>('/custody/check-out', {
        assetId: lk.asset.id,
        holderUserId: this.holder() && this.holder() !== me ? this.holder() : null,
        dueBackAt: dueAt,
        conditionOut: this.condition(),
        conditionOutNote: this.note().trim() || null,
        ...(acknowledgmentReason ? { acknowledgmentReason } : {}),
      });
      const who = rec.holderName ?? this.people().find((p) => p.id === this.holder())?.name ?? this.session.me()?.user.name ?? '';
      this.saved.saved(fmt(this.s.done, { asset: rec.assetShortCode, holder: who, due: siteDay(rec.dueBackAt, rec.siteTimeZone) }));
      await this.router.navigate(['/assets', rec.assetId]);
    } catch (x) {
      const warnings = acknowledgmentReason ? [] : checkOutWarnings(x);
      if (warnings.length) {
        this.busy.set(false);
        await this.warn(lk, warnings);
        return;
      }
      this.fail(x);
    } finally {
      this.busy.set(false);
    }
  }

  /**
   * Run 12 R4 (SAF-36-AC3; F505, F540): the holder lacks a current qualification the class asks for at check-out. The warning dialog lists
   * the warnings and asks a reason (Run 3 pattern); with a reason the check-out is sent again carrying it, cancelled nothing is saved.
   */
  private async warn(lk: CustodyLookupView, warnings: CheckOutWarning[]): Promise<void> {
    const holder = this.people().find((p) => p.id === this.holder())?.name ?? this.session.me()?.user.name ?? '';
    const data: ConfirmData = {
      title: fmt(this.s.warnTitle, { holder }), body: this.s.warnBody, records: warnings.map((w) => checkOutWarningText(w, holder)),
      confirmLabel: this.s.warnConfirm, reasonLabel: this.s.warnReason,
    };
    const reason = await firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '560px', autoFocus: 'first-tabbable', restoreFocus: true }).afterClosed());
    if (typeof reason === 'string' && reason.trim()) await this.submit(lk, reason.trim());
  }

  /** Server refusals: a lost race and the other conflicts become the refusal banner; field errors go to their fields. */
  private fail(x: unknown): void {
    if (!(x instanceof ApiError)) throw x;
    const code = problemCode(x);
    const detail = x.problem?.detail ?? '';
    if (code === 'custody_already_out' || code === 'custody_not_portable' || code === 'custody_asset_unavailable') {
      this.conflict.set(
        code === 'custody_already_out' ? { title: this.s.alreadyTitle, body: detail }
          : code === 'custody_not_portable' ? { title: this.s.notPortableTitle, body: detail }
            : { title: fmt(this.s.unavailableTitle, { status: statusText(this.lookup()?.asset.status ?? '').toLowerCase() }), body: detail },
      );
      return;
    }
    const fields = x.fieldErrors();
    const errs: Record<string, string> = {};
    const map: Record<string, string> = { dueBackAt: 'due', conditionOut: 'condition', holderUserId: 'holder' };
    for (const [k, msg] of Object.entries(fields)) if (map[k]) errs[map[k]] = msg;
    const fc = code ? FIELD_CODES[code] : undefined;
    if (fc && !errs[fc.field]) errs[fc.field] = detail || fc.text;
    if (Object.keys(errs).length && this.showErrors(errs)) return;
    if (x.kind === 'denied') this.failure.set({ title: this.s.deniedTitle, body: detail || this.s.deniedBody });
    else this.failure.set({ title: this.s.notSavedTitle, body: detail || this.c.unavailableBody });
    setTimeout(() => document.getElementById('out-fail')?.focus());
  }

  private showErrors(errs: Record<string, string>): boolean {
    this.errors.set(errs);
    const n = Object.keys(errs).length;
    this.summary.set(n === 0 ? null : n === 1 ? this.c.fixField : fmt(this.c.fixFields, { count: n }));
    if (n) setTimeout(() => document.getElementById('sum-h')?.focus());
    return n > 0;
  }

  /** Cancel discards what was typed, so nothing is left unsaved and the leave prompt never fires. */
  cancel(): void {
    this.dirty.clear(this.formKey);
    void this.router.navigate(this.asset ? ['/assets', this.asset] : ['/assets/custody']);
  }
}
