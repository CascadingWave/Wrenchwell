import { ChangeDetectionStrategy, Component, computed, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { en, fmt } from '../../core/i18n';
import { idn } from '../../core/strings/identity';
import { ConfirmData, ConfirmDialog, StateBanner } from '../../shell/ui';
import { StatusBadge, Tone } from '../../shell/table/status-badge';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { Saved } from '../../shell/feedback';
import { when } from '../records/common';
import { IpRange, detailOf, focusSoon, ipConflict, tone } from './models';

/** Status badge (UX1, rule 9.3): the shared icon-plus-word badge, its tone from the status (colour is never the only signal). */
@Component({
  selector: 'ww-idn-chip',
  imports: [StatusBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<ww-status-badge [label]="label()" [tone]="t()" />`,
})
export class IdnChip {
  readonly status = input.required<string>();
  readonly label = input.required<string>();
  readonly t = computed(() => badgeTone(this.status()));
}

/** The badge tone of an identity status (the chip classes of models.tone, as shared badge tones). */
export function badgeTone(status: string): Tone {
  return (tone(status).cls.replace('ww-chip--', '') as Tone) || 'neutral';
}

/** Validation summary (ui-spec section 5): announced, focusable, one line per problem. */
@Component({
  selector: 'ww-idn-summary',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (messages().length) {
      <div class="ww-banner ww-banner--error" role="alert" [id]="summaryId()" tabindex="-1">
        <span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ title() }}</h2><ul>@for (m of messages(); track $index) { <li>{{ m }}</li> }</ul></div>
      </div>
    }
  `,
})
export class ErrorSummary {
  readonly errors = input<Record<string, string>>({});
  readonly summaryId = input('ww-summary');
  readonly messages = computed(() => Object.values(this.errors()).filter((m) => !!m));
  readonly title = computed(() => fmt(idn.common.fixProblems, { count: this.messages().length }));
}

/** Row-version conflict (412): who changed it is not known to the client, so the banner offers reload or overwrite. */
@Component({
  selector: 'ww-idn-conflict',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-banner ww-banner--error" role="alert" id="ww-conflict" tabindex="-1">
      <span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
      <div><h2>{{ heading() }}</h2><p>{{ c.conflictBody }}</p>
        <div class="ww-actions">
          <button type="button" class="ww-btn" (click)="reload.emit()">{{ c.reload }}</button>
          <button type="button" class="ww-btn ww-btn--danger" (click)="overwrite.emit()">{{ c.overwrite }}</button>
        </div></div>
    </div>
  `,
})
export class ConflictBanner {
  readonly c = idn.common;
  readonly what = input.required<string>();
  readonly heading = computed(() => fmt(idn.common.conflictTitle, { what: this.what() }));
  readonly reload = output<void>();
  readonly overwrite = output<void>();
}

/** Opens the shared ConfirmDialog (Standards Guide C3) and resolves to the reason, true, or undefined on cancel. */
export async function confirmWith(dialog: MatDialog, data: ConfirmData): Promise<string | boolean | undefined> {
  return firstValueFrom(dialog.open(ConfirmDialog, { data, width: '520px' }).afterClosed());
}

/**
 * Address ranges of a person or a team (PLT-19): list, add, deactivate. A range that would refuse the saving
 * administrator's own current address is shown as a warning with "Save anyway"; one that would lock out the last
 * administrator is shown without a way to confirm.
 */
@Component({
  selector: 'ww-idn-ip-ranges',
  imports: [FormsModule, RouterLink, IdnChip, StateBanner, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <!-- Run 8 R4b PLT-19-R8-AC1 as ruled by K8-52: the phone warning WHERE the list is set (teams and users), before any range exists -->
    <div class="ww-banner ww-banner--hold" role="note"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
      <div><p>Phones on mobile data will be refused if this list is set. Apply it per group, for example office roles only.
        <a routerLink="/admin/devices/settings">Mobile settings</a></p></div></div>
    <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
      <caption class="ww-sr">{{ s.caption }}</caption>
      <thead><tr><th scope="col">{{ s.range }}</th><th scope="col">{{ s.description }}</th>@if (showSource()) { <th scope="col">{{ s.source }}</th> }
        <th scope="col">{{ s.addedBy }}</th><th scope="col">{{ s.addedOn }}</th><th scope="col">{{ c.statusLabel }}</th>@if (editable()) { <th scope="col">{{ cm.actions }}</th> }</tr></thead>
      <tbody>
        @for (r of ranges(); track r.id) {
          <tr><td class="ww-mono">{{ r.range }}</td><td>{{ r.description ?? c.dash }}</td>@if (showSource()) { <td>{{ s.appliesTo[r.appliesTo] ?? r.appliesTo }}</td> }
            <td>{{ r.addedByName }}</td><td><time [attr.datetime]="r.addedAt" [title]="r.addedAt | exact">{{ r.addedAt | friendly }}</time></td>
            <td><ww-idn-chip [status]="r.active ? 'active' : 'inactive'" [label]="r.active ? c.active : c.inactive" /></td>
            @if (editable()) { <td>@if (r.active) { <button type="button" class="ww-btn ww-btn-sm" (click)="deactivate(r)">{{ s.deactivate }}</button> }</td> }</tr>
        } @empty {
          <tr><td [attr.colspan]="showSource() ? 7 : 6">{{ s.none }}</td></tr>
        }
      </tbody>
    </table></div>
    @if (lockout(); as l) {
      <div class="ww-banner" [class.ww-banner--hold]="l.kind === 'own-lockout'" [class.ww-banner--error]="l.kind === 'last-admin'" role="alert" [id]="idPrefix() + '-lockout'" tabindex="-1">
        <span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
        <div><h3>{{ l.kind === 'own-lockout' ? s.lockoutTitle : s.lastAdminTitle }}</h3><p>{{ l.detail }}</p>
          @if (l.kind === 'own-lockout') {
            <div class="ww-actions">
              <button type="button" class="ww-btn ww-btn--danger" (click)="add(true)">{{ s.saveAnyway }}</button>
              <button type="button" class="ww-btn" (click)="lockout.set(null)">{{ cm.cancel }}</button>
            </div>
          }</div>
      </div>
    }
    <ww-state [error]="actionError()" what="change" [retryable]="false" />
    @if (editable()) {
      <form data-ww-form="common-add" class="ww-inline-form" (ngSubmit)="add(false)" novalidate>
        <div class="ww-field" [class.is-invalid]="err()['range']">
          <label [for]="idPrefix() + '-range'">{{ s.rangeLabel }} <span class="ww-req">{{ cm.required }}</span></label>
          <input class="ww-input" [id]="idPrefix() + '-range'" [name]="idPrefix() + '-range'" [(ngModel)]="range" maxlength="64"
            [attr.aria-invalid]="!!err()['range']" [attr.aria-describedby]="idPrefix() + '-range-h' + (err()['range'] ? ' ' + idPrefix() + '-range-e' : '')" />
          <span class="ww-hint" [id]="idPrefix() + '-range-h'">{{ s.rangeHint }}</span>
          @if (err()['range']) { <span class="ww-error" [id]="idPrefix() + '-range-e'">{{ err()['range'] }}</span> }
        </div>
        <div class="ww-field" [class.is-invalid]="err()['description']">
          <label [for]="idPrefix() + '-desc'">{{ s.description }} <span class="ww-req">{{ cm.optional }}</span></label>
          <input class="ww-input" [id]="idPrefix() + '-desc'" [name]="idPrefix() + '-desc'" [(ngModel)]="description" maxlength="200"
            [attr.aria-invalid]="!!err()['description']" [attr.aria-describedby]="err()['description'] ? idPrefix() + '-desc-e' : null" />
          @if (err()['description']) { <span class="ww-error" [id]="idPrefix() + '-desc-e'">{{ err()['description'] }}</span> }
        </div>
        <button type="submit" class="ww-btn" [disabled]="busy()">{{ s.addRange }}</button>
      </form>
    }
    <p class="ww-hint">{{ hint() }}</p>
  `,
})
export class IpRangesPanel {
  readonly s = idn.ip;
  readonly c = idn.common;
  readonly cm = en.common;
  private readonly api = inject(Api);
  private readonly dialog = inject(MatDialog);
  readonly ranges = input<IpRange[]>([]);
  /** POST path for a new range, for example /users/{id}/ip-ranges or /teams/{id}/ip-ranges. */
  readonly addPath = input.required<string>();
  readonly canEdit = input(false);
  readonly locked = input(false);
  readonly showSource = input(false);
  readonly hint = input('');
  readonly idPrefix = input('ip');
  readonly changed = output<void>();
  readonly editable = computed(() => this.canEdit() && !this.locked());
  readonly err = signal<Record<string, string>>({});
  readonly lockout = signal<{ kind: 'own-lockout' | 'last-admin'; detail: string } | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  private readonly saved = inject(Saved);
  readonly busy = signal(false);
  readonly when = when;
  range = '';
  description = '';

  async add(confirmOwnLockout: boolean): Promise<void> {
    this.actionError.set(null);
    if (!this.range.trim()) {
      this.err.set({ range: idn.ip.rangeRequired });
      focusSoon(this.idPrefix() + '-range');
      return;
    }
    this.err.set({});
    this.busy.set(true);
    try {
      await this.api.post(this.addPath(), { range: this.range.trim(), description: this.description.trim() || null, confirmOwnLockout });
      this.lockout.set(null);
      this.saved.saved(fmt(idn.ip.added, { range: this.range.trim() }));
      this.range = '';
      this.description = '';
      this.changed.emit();
    } catch (e) {
      const kind = ipConflict(e);
      if (kind) {
        this.lockout.set({ kind, detail: detailOf(e) });
        focusSoon(this.idPrefix() + '-lockout');
      } else if (e instanceof ApiError && e.kind === 'validation') {
        this.lockout.set(null);
        this.err.set(e.fieldErrors());
        focusSoon(this.idPrefix() + '-range');
      } else {
        this.lockout.set(null);
        this.actionError.set(e as ApiError);
      }
    } finally {
      this.busy.set(false);
    }
  }

  async deactivate(r: IpRange): Promise<void> {
    const ok = await confirmWith(this.dialog, { title: fmt(idn.ip.deactivateTitle, { range: r.range }), body: idn.ip.deactivateBody, records: [r.range], confirmLabel: idn.ip.deactivate, danger: true });
    if (ok !== true) return;
    this.actionError.set(null);
    try {
      await this.api.post(`/ip-ranges/${r.id}/deactivate`);
      this.changed.emit();
    } catch (e) {
      this.actionError.set(e as ApiError);
    }
  }
}
