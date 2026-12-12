import { ChangeDetectionStrategy, Component, effect, inject, input, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api } from '../../core/api';
import { Session } from '../../core/session';
import { listOf } from '../identity/r4-models';

/**
 * Run 13 R3 close (F1281, R3-Q2): the words of the asset page's pack record links. Lazy only (the asset detail chunk); inline, because the
 * initial bundle has no room (the Run 9 R6 cards' rule).
 */
export const ASSET_PACK_RECORD_TEXT = {
  title: 'Records of this asset',
  intro: 'Start a record about this asset; the form names the asset for you.',
  newLine: 'New {type}',
};

interface TypeName { code: string; name: string }

/** "Periodic inspection report" reads "periodic inspection report" after "New"; a name starting with an acronym (DVIR) keeps its case. */
export function newRecordLabel(name: string): string {
  const lower = name.length > 1 && name[1] === name[1].toLowerCase() ? name[0].toLowerCase() + name.slice(1) : name;
  return ASSET_PACK_RECORD_TEXT.newLine.replace('{type}', lower);
}

/**
 * Run 13 R3 close (F1281, R3-Q2): the pack record types a person starts from an asset of a pack class. The class's pack data names them
 * (pack_config.asset_record_types, read with the class rules by the asset page); each one the caller's record types list (GET
 * /pack-records/types, the types on for the caller) includes becomes a link "New <type>" to the new-record form with ?assetId= (and the
 * asset's site). Shown only to a person who can create pack records; nothing is shown when the class names none or the types cannot be read.
 */
@Component({
  selector: 'ww-asset-pack-records',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (links().length) {
      <section class="ww-card" id="t-pack-records" data-testid="asset-pack-records">
        <h2 id="t-pack-records-h" tabindex="-1">{{ s.title }}</h2>
        <p class="ww-hint">{{ s.intro }}</p>
        <ul>@for (l of links(); track l.code) {
          <li><a class="ww-rec" [routerLink]="['/records/pack', l.code, 'new']" [queryParams]="{ assetId: assetId(), siteId: siteId() || null }">{{ l.label }}</a></li>
        }</ul>
      </section>
    }
  `,
})
export class AssetPackRecordLinks {
  readonly assetId = input.required<string>();
  readonly siteId = input<string | null>(null);
  /** The record type codes the class's pack data names (pack_config.asset_record_types). */
  readonly codes = input<string[] | null | undefined>([]);
  readonly s = ASSET_PACK_RECORD_TEXT;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  readonly links = signal<{ code: string; label: string }[]>([]);

  constructor() {
    effect(() => {
      const codes = (this.codes() ?? []).filter((c) => typeof c === 'string' && c.length > 0);
      untracked(() => void this.load(codes));
    });
  }

  private async load(codes: string[]): Promise<void> {
    if (!codes.length || !this.session.can('pack_records.create')) {
      this.links.set([]);
      return;
    }
    try {
      const types = listOf<TypeName>(await this.api.get<unknown>('/pack-records/types'));
      this.links.set(codes.map((c) => types.find((t) => t.code === c)).filter((t): t is TypeName => !!t).map((t) => ({ code: t.code, label: newRecordLabel(t.name) })));
    } catch {
      this.links.set([]); // no type read (no pack_records.view): no link; the list screen still offers New record
    }
  }
}
