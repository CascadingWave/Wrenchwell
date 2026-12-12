import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { Api } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { PickItem } from './reports-r3';
import { rpt } from './reports-strings';

export interface ShareChoice { roles: string[]; siteIds: string[] }

/**
 * Run 6 R3b the share form of a dashboard (rpt-dash-share-form) and of a saved report (rpt-share-form) (RPT-22-AC5, RPT-02-AC5): roles from
 * the server's audience picker GET /reports/audiences (roles holding reports.view, K320), optionally narrowed to sites. The body REPLACES the
 * audience; the form states that sharing never widens anyone's data (the viewer's own access always applies). The page sends the POST.
 */
@Component({
  selector: 'ww-rpt-share-form',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rpt-form{max-width:640px;min-width:0}.rpt-checks{list-style:none;margin:0;padding:0;display:grid;gap:var(--ww-s1)}
    fieldset{border:0;padding:0;margin:0 0 var(--ww-s3);min-width:0}`],
  template: `
    <section class="ww-card" role="dialog" aria-modal="false" [attr.aria-labelledby]="formKey() + '-h'">
      <h2 [id]="formKey() + '-h'">{{ heading() }}</h2>
      <form class="ww-form rpt-form" [attr.data-ww-form]="formKey()" novalidate (submit)="$event.preventDefault(); submit()">
        <p>{{ s.neverWidens }}</p>
        @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
        <fieldset [attr.aria-describedby]="errors()['roles'] ? formKey() + '-roles-e' : null">
          <legend>{{ s.roles }}</legend>
          @if (!audiences().length) { <p class="ww-hint">{{ s.noRoles }}</p> }
          <ul class="rpt-checks">
            @for (r of audiences(); track r.id) {
              <li><label><input type="checkbox" name="roles" [value]="r.id" [checked]="roles().has(r.id)" (change)="flip(roles, r.id)"> {{ r.name }}</label></li>
            }
          </ul>
          @if (errors()['roles']; as e) { <span class="ww-error" [id]="formKey() + '-roles-e'">{{ e }}</span> }
        </fieldset>
        @if (sites().length > 1) {
          <fieldset>
            <legend>{{ s.sites }}</legend>
            <p class="ww-hint">{{ s.sitesHint }}</p>
            <ul class="rpt-checks">
              @for (st of sites(); track st.id) {
                <li><label><input type="checkbox" name="siteIds" [value]="st.id" [checked]="siteIds().has(st.id)" (change)="flip(siteIds, st.id)"> {{ st.name }}</label></li>
              }
            </ul>
            @if (errors()['siteIds']; as e) { <span class="ww-error">{{ e }}</span> }
          </fieldset>
        }
        <div class="ww-formfoot">
          <button type="button" class="ww-btn" (click)="cancelled.emit()">{{ c.cancel }}</button>
          <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.save }}</button>
        </div>
      </form>
    </section>
  `,
})
export class ShareForm implements OnInit {
  readonly s = rpt.share;
  readonly c = rpt.common;
  private readonly api = inject(Api);
  private readonly session = inject(Session);

  readonly formKey = input.required<string>();
  readonly name = input('');
  readonly initialRoles = input<string[]>([]);
  readonly initialSites = input<string[]>([]);
  readonly busy = input(false);
  readonly failure = input<string | null>(null);
  readonly errors = input<Record<string, string>>({});
  readonly saved = output<ShareChoice>();
  readonly cancelled = output<void>();

  readonly audiences = signal<PickItem[]>([]);
  readonly roles = signal(new Set<string>());
  readonly siteIds = signal(new Set<string>());
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly heading = computed(() => fmt(this.s.title, { name: this.name() }));

  ngOnInit(): void {
    this.roles.set(new Set(this.initialRoles()));
    this.siteIds.set(new Set(this.initialSites()));
    this.api.get<PickItem[]>('/reports/audiences').then((a) => this.audiences.set(Array.isArray(a) ? a : []), () => this.audiences.set([]));
  }

  flip(set: typeof this.roles, id: string): void {
    const next = new Set(set());
    if (next.has(id)) next.delete(id);
    else next.add(id);
    set.set(next);
  }

  submit(): void {
    if (this.busy()) return;
    this.saved.emit({ roles: [...this.roles()], siteIds: [...this.siteIds()] });
  }
}
