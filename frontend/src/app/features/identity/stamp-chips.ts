import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { fmt } from '../../core/i18n';
import { idnR6 } from '../../core/strings/identity-r6';

/**
 * Run 14 R6 (REF-60 to REF-63; spec 2.6, 9): the read-only certification stamp of a saved record (pack-own row or pack record field): one chip
 * per qualification of the performer as it stood that day (the type name and its status; never the certificate number on a screen chip) and,
 * when the save answered stampWarnings, a non-blocking banner listing them ("Saved. ... Listed for review."). The stamp is the server's; this
 * component only shows it.
 */
export interface StampWarning { code: string; message?: string | null; userId?: string | null }
interface StampCert { type?: string; status?: string }

/** A stamp value as stored: a JSON object, JSON text of one, or nothing. */
export function stampOf(value: unknown): Record<string, unknown> | null {
  if (!value) return null;
  if (typeof value === 'object') return value as Record<string, unknown>;
  if (typeof value !== 'string') return null;
  try {
    const parsed = JSON.parse(value) as unknown;
    return typeof parsed === 'string' ? stampOf(parsed) : (parsed as Record<string, unknown>);
  } catch {
    return null;
  }
}

@Component({
  selector: 'ww-stamp-chips',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (warnings().length) {
      <div class="ww-banner ww-banner--warning" role="status" data-testid="stamp-warning"><p>{{ savedLine() }}</p>
        <ul>@for (w of warnings(); track $index) { <li>{{ flagText(w.code, w.message) }}</li> }</ul></div>
    }
    @if (certs().length || role()) {
      <p class="ww-hint">{{ s.chips }}@if (asOf()) { ({{ asOf() }}) }</p>
      <ul class="ww-chiplist" [attr.aria-label]="s.chips">
        @for (c of certs(); track $index) { <li><span class="ww-chip" data-testid="stamp-chip">{{ c.type }}: {{ c.status }}</span></li> }
        @for (f of flags(); track f) { <li><span class="ww-chip ww-chip--warning" data-testid="stamp-chip">{{ flagText(f) }}</span></li> }
      </ul>
    }
  `,
})
export class StampChips {
  readonly s = idnR6.stamp;
  /** The performer stamp (performer_cert / performerCert). */
  readonly stamp = input<unknown>(null);
  /** The stamp flags of the row (stamp_flags), when the stamp itself is not at hand. */
  readonly rowFlags = input<string[] | null | undefined>(null);
  readonly warnings = input<StampWarning[]>([]);

  private readonly parsed = computed(() => stampOf(this.stamp()));
  readonly certs = computed(() => {
    const p = this.parsed()?.['performer'] as { certs?: StampCert[] } | null | undefined;
    return (p?.certs ?? []).filter((c) => c?.type).map((c) => ({ type: c.type!, status: c.status ?? '' }));
  });
  readonly flags = computed(() => {
    const f = this.parsed()?.['flags'];
    return Array.isArray(f) ? (f as string[]) : (this.rowFlags() ?? []);
  });
  readonly role = computed(() => (this.parsed()?.['role'] as string | undefined) ?? '');
  readonly asOf = computed(() => (this.parsed()?.['as_of'] as string | undefined) ?? '');
  readonly savedLine = computed(() => fmt(this.s.saved, { text: this.s.listed }));

  flagText = (code: string, message?: string | null) => this.s.flags[code] ?? message ?? code;
}
