import { Signal, computed, signal } from '@angular/core';
import type { Api } from '../../core/api';
import { PickItem } from './reports-r3';
import { itemsOf } from './reports-r4';

/** The pause after the last keystroke before the people search asks the server (milliseconds). */
const SEARCH_PAUSE_MS = 250;

/**
 * Run 17 R4 (F1934): the recipients picker of the report forms (schedule form, KPI alert rule form, executive summary send form). The server's
 * picker GET /reports/people answers at most 50 active people by name, so the picker also searches it (GET /reports/people?q=<words>): anyone of
 * the organization can be found. The people already chosen stay chosen and stay listed (first) while the search shows other names; the picker
 * remembers every name it has seen so a chosen person keeps their name. Plain class with signals (no component, no control library).
 */
export class PeopleSearch {
  /** The words in the search box. */
  readonly term = signal('');
  /** True once the server has answered a first time (a refused or failed load leaves it false, so the next open asks again). */
  readonly loaded = signal(false);
  /** The people to list: the chosen ones not among the answer, then the server's answer for the current words. */
  readonly shown: Signal<PickItem[]>;
  private readonly answer = signal<PickItem[]>([]);
  private readonly names = signal(new Map<string, string>());
  private seq = 0;
  private timer: ReturnType<typeof setTimeout> | null = null;

  constructor(private readonly api: Api, chosen: Signal<ReadonlySet<string>>) {
    this.shown = computed(() => {
      const list = this.answer();
      const listed = new Set(list.map((p) => p.id));
      const names = this.names();
      const kept = [...chosen()].filter((id) => !listed.has(id)).map((id) => ({ id, name: names.get(id) ?? id }));
      return [...kept, ...list];
    });
  }

  /** The name of a person the picker has seen (else the id). */
  nameOf(id: string): string {
    return this.names().get(id) ?? id;
  }

  /** Remembers names the page already has (an edited rule's recipients). */
  remember(people: readonly { id: string; name?: string | null }[]): void {
    const next = new Map(this.names());
    for (const p of people) if (p.name) next.set(p.id, p.name);
    this.names.set(next);
  }

  /** The search box changed: asks the server after a short pause (the latest words win). */
  typed(words: string): void {
    this.term.set(words);
    if (this.timer !== null) clearTimeout(this.timer);
    this.timer = setTimeout(() => {
      this.timer = null;
      void this.load(words);
    }, SEARCH_PAUSE_MS);
  }

  /**
   * Orchestrator R3-R5 gate item 4: drops a pending typed search and ignores an answer still on its way (the term was reset, the form opened
   * or closed, the page went away).
   */
  cancel(): void {
    if (this.timer !== null) {
      clearTimeout(this.timer);
      // review round 2 (CR2-3b): a dropped search leaves the list of the older words, so the next open reloads
      this.loaded.set(false);
    }
    this.timer = null;
    this.seq++;
  }

  /** Cancels any pending search and clears the words (a form opening afresh). */
  reset(): void {
    this.cancel();
    this.term.set('');
  }

  /** Reads GET /reports/people (with q when there are words); an answer to older words is ignored. */
  async load(words = ''): Promise<void> {
    const n = ++this.seq;
    let list: PickItem[];
    try {
      list = itemsOf<PickItem>(await this.api.get<unknown>('/reports/people', { q: words.trim() }));
    } catch {
      // Orchestrator R3-R5 gate item 5: a failed load shows nobody and leaves loaded false, so the next open asks the server again
      if (n === this.seq) {
        this.answer.set([]);
        this.loaded.set(false); // review round 2 (CR2-3a): also after an earlier success
      }
      return;
    }
    if (n !== this.seq) return;
    this.remember(list);
    this.answer.set(list);
    this.loaded.set(true);
  }
}
