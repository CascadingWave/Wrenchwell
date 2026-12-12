import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { fmt } from '../../core/i18n';
import { idnR6 } from '../../core/strings/identity-r6';

/**
 * Run 14 R6 (REF-59, spec 6 and 9): the certification on record of a person, as the people reads answer it (additive field certification
 * {state, types[], asOf?}; only when a pack with certification types is on at the site; never a certificate number). Shown in the pickers
 * (the assign page, pack record people fields). The words name what is on record, never a claim: the type names held, else "No
 * certification", "Suspended", "Revoked", "Expired" or "Apprentice". Nothing renders when the read carries no certification.
 */
export interface PersonCertification { state?: string | null; types?: string[] | null; asOf?: string | null }

@Component({
  selector: 'ww-person-cert-badge',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `@if (text()) { <span class="ww-chip" [class.ww-chip--warning]="warn()" data-testid="cert-badge" [attr.title]="tip()" [attr.aria-label]="label()">{{ text() }}</span> }`,
})
export class PersonCertBadge {
  readonly certification = input<PersonCertification | null | undefined>(null);
  private readonly b = idnR6.badge;

  readonly text = computed(() => {
    const c = this.certification();
    if (!c) return '';
    const types = (c.types ?? []).filter((t) => !!t);
    switch (c.state) {
      case 'suspended': return this.b.suspended;
      case 'revoked': return this.b.revoked;
      case 'expired': return this.b.expired;
      case 'apprentice': return this.b.apprentice;
      case 'none': return this.b.none;
      case null: case undefined: case '': return types.length ? types.join(', ') : '';
      default: return types.length ? types.join(', ') : this.b.none;
    }
  });

  readonly warn = computed(() => !!this.certification() && !['certified', 'held', 'active'].includes(this.certification()?.state ?? ''));
  readonly tip = computed(() => (this.certification()?.asOf ? fmt(this.b.title, { date: this.certification()!.asOf! }) : null));
  readonly label = computed(() => fmt(this.b.label, { text: this.text() }));
}
