import { ChangeDetectionStrategy, Component, effect, inject, input, signal } from '@angular/core';
import { Api } from '../../core/api';
import { fmt } from '../../core/i18n';
import { day } from '../records/common';
import { astR12 } from './assets-strings-r7';

/** Run 12 R4 (SAF-60, SAF-61; spec 5): GET /assets/{id}/return-readiness. */
export interface ReturnReadiness {
  assetId: string;
  status: string;
  idleSince: string | null;
  requiredTiers: string[];
  presentTiers: { tier: string; inspectionId: string; performedOn: string }[];
  missingTiers: string[];
  confirmations: { label: string; passed: boolean }[];
  missingConfirmations: string[];
  ready: boolean;
}

/** The statuses a return to service leaves (the list is read only for these; an asset in service has nothing to return from). */
export const RETURN_STATUSES: readonly string[] = ['standby', 'mothballed', 'out_of_service'];

/** A tier code in words (pack data names the tiers; an unknown code is shown as its words, never hidden). */
export function tierText(tier: string): string {
  const known = astR12.readiness.tiers[tier];
  if (known) return known;
  const words = tier.replace(/_/g, ' ');
  return words.charAt(0).toUpperCase() + words.slice(1);
}

/** "Idle since 2027-03-01 (12 days)." or null when the asset has no idle date. */
export function idleText(idleSince: string | null | undefined, idleDays: number | null | undefined): string | null {
  if (!idleSince) return null;
  return idleDays !== null && idleDays !== undefined
    ? fmt(astR12.readiness.idleSince, { date: day(idleSince), days: idleDays })
    : fmt(astR12.readiness.idleSinceNoDays, { date: day(idleSince) });
}

/**
 * Run 12 R4 (SAF-59-AC3, SAF-60, SAF-61; spec 6, F727): a card inside the existing asset detail (no new screen). It shows the idle date and
 * days, "Initial inspection pending" while an initial-tier inspection is open, and, for an asset that is idle or out of service, the
 * return-to-service readiness list read from the server: required, present and missing inspection tiers, the confirmations and whether the
 * asset is ready. The browser decides nothing: the list is the server's; a failed read says so and never shows "ready".
 */
@Component({
  selector: 'ww-asset-readiness',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (initialPending()) {
      <div class="ww-banner ww-banner--hold" role="status" data-testid="initial-pending"><span class="ww-banner-ico" aria-hidden="true">&#9873;</span>
        <div><h2>{{ s.initialPending }}</h2><p>{{ s.initialPendingBody }}</p></div></div>
    }
    @if (showsCard()) {
      <div class="ww-card" id="t-readiness" data-testid="readiness">
        <h2 id="t-readiness-h" tabindex="-1">{{ r.title }}</h2>
        @if (idle(); as t) { <p data-testid="idle-days">{{ t }}</p> }
        @if (loading()) { <p class="ww-loading" role="status">{{ r.loading }}</p> }
        @else if (failed()) { <p class="ww-hint" role="status" data-testid="readiness-failed">{{ r.unavailable }}</p> }
        @else if (view(); as v) {
          <p class="ww-hint">{{ r.intro }}</p>
          @if (!v.requiredTiers.length && !v.confirmations.length) { <p data-testid="readiness-none">{{ r.noneRequired }}</p> }
          @else {
            <dl class="ww-kv">
              <dt>{{ r.required }}</dt><dd data-testid="readiness-required">{{ tiers(v.requiredTiers) }}</dd>
              <dt>{{ r.present }}</dt>
              <dd data-testid="readiness-present">@for (p of v.presentTiers; track p.inspectionId) { {{ presentLine(p) }}<br /> } @empty { {{ r.none }} }</dd>
              <dt>{{ r.missing }}</dt><dd data-testid="readiness-missing">{{ tiers(v.missingTiers) }}</dd>
            </dl>
            @if (v.confirmations.length) {
              <h3>{{ r.confirmations }}</h3>
              <ul data-testid="readiness-confirmations">@for (c of v.confirmations; track c.label) {
                <li>{{ c.label }}: <span class="ww-chip" [class.ww-chip--success]="c.passed" [class.ww-chip--warning]="!c.passed">{{ c.passed ? r.confirmationPassed : r.confirmationOpen }}</span></li>
              }</ul>
            }
            @if (v.missingConfirmations.length) {
              <p data-testid="readiness-missing-confirmations"><b>{{ r.missingConfirmations }}:</b> {{ v.missingConfirmations.join('; ') }}</p>
            }
          }
          <p data-testid="readiness-ready"><span class="ww-chip" [class.ww-chip--success]="v.ready" [class.ww-chip--danger]="!v.ready">{{ v.ready ? r.ready : r.notReady }}</span></p>
        }
      </div>
    }
  `,
  // Run 12 R4c (D-4): a long readiness or confirmation chip wraps inside the card at 320 px (component style; the --ww-* tokens and the
  // global .ww-chip rule in ww.css stay as they are)
  styles: [`.ww-chip { white-space: normal; max-width: 100%; }`],
})
export class AssetReadinessCard {
  readonly s = astR12;
  readonly r = astR12.readiness;
  readonly assetId = input.required<string>();
  readonly status = input.required<string>();
  readonly idleSince = input<string | null | undefined>(null);
  readonly idleDays = input<number | null | undefined>(null);
  readonly initialPending = input<boolean | null | undefined>(false);
  /** Bumped by the page after a change (status, alteration), so the list is read again. */
  readonly refresh = input<number | string>(0);
  private readonly api = inject(Api);
  readonly view = signal<ReturnReadiness | null>(null);
  readonly loading = signal(false);
  readonly failed = signal(false);
  private seq = 0;

  readonly showsCard = () => RETURN_STATUSES.includes(this.status()) || !!this.idle();
  readonly idle = () => idleText(this.idleSince(), this.idleDays());
  readonly tiers = (list: string[]) => (list.length ? list.map(tierText).join(', ') : this.r.none);
  readonly presentLine = (p: { tier: string; performedOn: string }) => fmt(this.r.presentLine, { tier: tierText(p.tier), date: day(p.performedOn) });

  constructor() {
    effect(() => {
      const id = this.assetId();
      const status = this.status();
      this.refresh();
      void this.load(id, status);
    });
  }

  private async load(id: string, status: string): Promise<void> {
    const mine = ++this.seq;
    this.view.set(null);
    this.failed.set(false);
    if (!RETURN_STATUSES.includes(status)) return;
    this.loading.set(true);
    try {
      const v = await this.api.get<ReturnReadiness>(`/assets/${id}/return-readiness`);
      if (mine === this.seq) this.view.set(v);
    } catch {
      if (mine === this.seq) this.failed.set(true);
    } finally {
      if (mine === this.seq) this.loading.set(false);
    }
  }
}
