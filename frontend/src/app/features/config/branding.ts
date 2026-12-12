import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { Api } from '../../core/api';
import { fmt } from '../../core/i18n';
import { cfg } from '../../core/strings/config';
import { BrandingView } from './common';

/** Top bar palette keys are token names (no hard-coded colours): the key picks which --ww-* token paints the top bar. */
export const TOP_BAR_TOKENS: Record<string, string> = {
  brand: '--ww-brand', tint: '--ww-tint', 'nav-active': '--ww-nav-active', sidebar: '--ww-sidebar', surface: '--ww-surface',
  info: '--ww-chip-info-bg', success: '--ww-chip-success-bg', neutral: '--ww-chip-neutral-bg',
};

export function topBarValue(key: string | null | undefined): string {
  return `var(${TOP_BAR_TOKENS[key ?? 'brand'] ?? TOP_BAR_TOKENS['brand']})`;
}

/** Sets --ww-top-bg, read by the .ww-top rule in ww.css. */
export function setTopBar(key: string | null | undefined): void {
  document.documentElement.style.setProperty('--ww-top-bg', topBarValue(key));
}

/** Loads the organization branding and applies the top bar colour. Fire and forget: a failure keeps the default. */
export async function applyBranding(api: Api): Promise<BrandingView | null> {
  try {
    const b = await api.get<BrandingView>('/branding');
    setTopBar(b.topBar);
    return b;
  } catch {
    return null;
  }
}

/** Admin sidebar items of round R3 (appended to the staff shell's admin list). */
export const CONFIG_NAV = [
  { label: cfg.nav.sites, link: '/admin/sites', permission: 'sites.view' },
  { label: cfg.nav.settings, link: '/admin/settings', permission: 'organization.view' },
  { label: cfg.nav.configChanges, link: '/admin/config-changes', permission: 'configuration.view' },
];

/** The printed-output header (PLT-38): licensee name plus the logo when one exists, otherwise the name alone. */
@Component({
  selector: 'ww-print-preview',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-card" data-testid="print-preview">
      <h3>{{ s.previewTitle }}</h3>
      <p class="ww-hint">{{ s.previewHint }}</p>
      <div class="ww-card">
        @if (hasLogo()) { <img [src]="logoSrc()" [alt]="alt()" height="48" /> }
        <p><b data-testid="preview-name">{{ name() }}</b></p>
      </div>
    </div>
  `,
})
export class PrintPreview {
  readonly s = cfg.settings;
  readonly name = input('');
  readonly hasLogo = input(false);
  readonly rowVersion = input<string | number>('');
  readonly logoSrc = computed(() => `/api/v1/branding/logo?v=${encodeURIComponent(String(this.rowVersion()))}`);
  readonly alt = computed(() => fmt(cfg.settings.logoAlt, { name: this.name() }));
}
