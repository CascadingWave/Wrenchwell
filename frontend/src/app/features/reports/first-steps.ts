import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { rptR7 } from './reports-strings-r7';

/** GET /onboarding/first-steps (Run 7 R3 FirstStepsService): the nine steps in server order. */
interface FirstStep { id: string; state: 'done' | 'todo' | 'blocked' | string; count: number; link: string | null; needs: string | null }
interface FirstStepsView { asOf: string; steps: FirstStep[] }

/**
 * Run 7 R3 (ONB-R7-4, RB-14): the "First steps" card above Home (both branches), for a person holding imports.administer on ALL sites only;
 * anyone else causes no request. Every state, count and link is the server's. All steps done: no card. A failed read fails quietly inside
 * the card (its own Try again; no alert banner), so Home keeps working. No form (AC7). Lazy: part of the Home chunk only.
 */
@Component({
  selector: 'ww-first-steps',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.fs-sum{cursor:pointer;display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:baseline}.fs-sum h2{margin:0;display:inline}
    .fs-list{margin:var(--ww-s2) 0 0;padding-inline-start:var(--ww-s5)}.fs-list li{margin:var(--ww-s1) 0;display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:center}`],
  template: `
    @if (allowed && show()) {
      <section class="ww-card" aria-labelledby="fs-h">
        <details open>
          <summary class="fs-sum"><h2 id="fs-h">{{ s.title }}</h2>@if (view(); as v) { <span>{{ doneText(v) }}</span> }</summary>
          @if (failed()) {
            <p>{{ s.failed }}</p>
            <button type="button" class="ww-btn" (click)="load()">{{ s.retry }}</button>
          } @else if (view(); as v) {
            <ol class="fs-list">
              @for (st of v.steps; track st.id) {
                <li>
                  @if (st.link && st.state !== 'blocked') { <a [routerLink]="st.link">{{ label(st) }}</a> } @else { <span>{{ label(st) }}</span> }
                  <span [class]="'ww-status ww-status--' + tone(st)">{{ stateWord(st) }}</span>
                  @if (st.count > 0) { <span class="ww-muted">{{ countText(st) }}</span> }
                  @if (st.state === 'blocked' && st.needs) { <span class="ww-hint">{{ needsText(st) }}</span> }
                </li>
              }
            </ol>
          } @else { <p class="ww-loading" role="status">{{ s.loading }}</p> }
        </details>
      </section>
    }
  `,
})
export class FirstStepsCard implements OnInit {
  readonly s = rptR7.firstSteps;
  private readonly api = inject(Api);
  readonly allowed = inject(Session).canOnAllSites('imports.administer');
  readonly view = signal<FirstStepsView | null>(null);
  readonly failed = signal(false);
  /** Hidden once every step is done. */
  readonly show = computed(() => {
    const v = this.view();
    return !v || !v.steps.length || v.steps.some((x) => x.state !== 'done');
  });

  label = (st: FirstStep) => this.s.labels[st.id] ?? st.id;
  stateWord = (st: FirstStep) => this.s.states[st.state] ?? st.state;
  tone = (st: FirstStep) => (st.state === 'done' ? 'success' : st.state === 'blocked' ? 'warning' : 'neutral');
  countText = (st: FirstStep) => fmt(this.s.count, { n: st.count });
  needsText = (st: FirstStep) => fmt(this.s.needs, { needs: st.needs ?? '' });
  doneText = (v: FirstStepsView) => fmt(this.s.done, { n: v.steps.filter((x) => x.state === 'done').length, total: v.steps.length });

  ngOnInit(): void {
    if (this.allowed) void this.load();
  }

  async load(): Promise<void> {
    this.failed.set(false);
    this.view.set(null);
    try {
      const v = await this.api.get<FirstStepsView>('/onboarding/first-steps');
      this.view.set({ ...v, steps: v.steps ?? [] });
    } catch {
      this.failed.set(true);
    }
  }
}
