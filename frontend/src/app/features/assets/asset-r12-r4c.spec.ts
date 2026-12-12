import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { AssetReadinessCard } from './asset-readiness-r12';

/**
 * Run 12 R4c fix slice (QA, red first): D-4 of the R4 runtime validation (dev_scratch\r4\runtime_validation_r4.md). At 320 x 640 the
 * readiness card's "Ready: the records needed for the return to service are present." chip (span.ww-chip, white-space nowrap from the global
 * ww.css) is 409 px wide and the page scrolls sideways; the same markup carries "Not ready" and the confirmation chips.
 * QA reading (robust without a layout engine): the card is mounted with the global stylesheet (src/styles/ww.css) loaded into the document
 * beside the component's own styles; for every chip inside the card, the white-space that wins the cascade (the rules matching the element,
 * by !important, specificity and source order; rules inside a narrow-screen max-width media query count, print rules do not; an inline style
 * counts) is not nowrap / pre, so a long chip text wraps. The card and its chips carry no fixed width (no inline width or min-width in px
 * above 320). The Developer chooses the fix (a wrapping chip class in the card, a component style, or a ww.css modifier).
 */

type Fs = { readFileSync(p: string, enc: 'utf8'): string; existsSync(p: string): boolean };
const proc = (globalThis as unknown as { process: { cwd(): string; getBuiltinModule(m: string): unknown } }).process;
const fs = proc.getBuiltinModule('node:fs') as Fs;

function wwCss(): string {
  for (const p of [`${proc.cwd()}/src/styles/ww.css`, `${proc.cwd()}/frontend/src/styles/ww.css`]) if (fs.existsSync(p)) return fs.readFileSync(p, 'utf8');
  throw new Error(`src/styles/ww.css not found from ${proc.cwd()}`);
}

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(h: { detectChanges(): void }, rounds = 6): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

/** Specificity of one simple selector as [ids, classes + attributes + pseudo-classes, types]. */
function specificity(sel: string): [number, number, number] {
  const s = sel.replace(/::?(before|after|first-line|first-letter|marker|placeholder)\b/g, '');
  const ids = (s.match(/#[\w-]+/g) ?? []).length;
  const classes = (s.match(/\.[\w-]+/g) ?? []).length + (s.match(/\[[^\]]+\]/g) ?? []).length + (s.match(/:(?!:)[\w-]+/g) ?? []).length;
  const types = (s.replace(/\[[^\]]+\]/g, '').match(/(^|[\s>+~])[a-zA-Z][\w-]*/g) ?? []).length;
  return [ids, classes, types];
}

const cmp = (a: [number, number, number], b: [number, number, number]) => a[0] - b[0] || a[1] - b[1] || a[2] - b[2];

/** Narrow-screen media rules count (the 320 px phone); print and wide-only rules do not. */
function mediaApplies(text: string): boolean {
  if (/print/i.test(text)) return false;
  const min = /min-width:\s*(\d+)px/i.exec(text);
  if (min && Number(min[1]) > 320) return false;
  const max = /max-width:\s*(\d+)px/i.exec(text);
  return !max || Number(max[1]) >= 320;
}

/** The white-space that wins the cascade for the element (the stylesheets of the document and the inline style). */
function winningWhiteSpace(el: Element): string {
  type Win = { important: boolean; spec: [number, number, number]; order: number; value: string };
  const won: { best: Win | null } = { best: null };
  let order = 0;
  const visit = (rules: CSSRuleList) => {
    for (const rule of [...rules]) {
      order++;
      if ((rule as CSSMediaRule).media && (rule as CSSMediaRule).cssRules) {
        if (mediaApplies((rule as CSSMediaRule).media.mediaText)) visit((rule as CSSMediaRule).cssRules);
        continue;
      }
      const sr = rule as CSSStyleRule;
      if (!sr.selectorText || !sr.style) continue;
      const value = sr.style.getPropertyValue('white-space');
      if (!value) continue;
      const important = sr.style.getPropertyPriority('white-space') === 'important';
      for (const sel of sr.selectorText.split(',').map((x) => x.trim())) {
        if (/::/.test(sel)) continue; // a pseudo-element is not the chip's own box
        let hit = false;
        try {
          hit = el.matches(sel);
        } catch {
          hit = false;
        }
        if (!hit) continue;
        const cand = { important, spec: specificity(sel), order, value: value.trim() };
        const best = won.best;
        if (!best || (cand.important !== best.important ? cand.important : cmp(cand.spec, best.spec) > 0 || (cmp(cand.spec, best.spec) === 0 && cand.order >= best.order))) won.best = cand;
      }
    }
  };
  for (const sheet of [...document.styleSheets]) {
    try {
      visit(sheet.cssRules);
    } catch {
      /* an unreadable sheet is skipped */
    }
  }
  const inline = (el as HTMLElement).style?.getPropertyValue('white-space');
  if (inline && !won.best?.important) return inline.trim();
  return won.best?.value ?? 'normal';
}

describe('Run 12 R4c: the readiness chips wrap at 320 px (D-4)', () => {
  const READY = {
    assetId: 'a1', status: 'out_of_service', idleSince: null, requiredTiers: [], presentTiers: [], missingTiers: [],
    confirmations: [
      { label: 'Guards reinstalled after the hoist brake repair on the north runway', passed: true },
      { label: 'Safety devices reactivated', passed: false },
    ],
    missingConfirmations: ['Safety devices reactivated'], ready: true,
  };
  let style: HTMLStyleElement | undefined;

  beforeEach(() => {
    style = document.createElement('style');
    style.setAttribute('data-qa', 'ww-css');
    style.textContent = wwCss();
    document.head.appendChild(style);
  });

  afterEach(() => style?.remove());

  async function mount(view: unknown) {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    const http = TestBed.inject(HttpTestingController);
    const f = TestBed.createComponent(AssetReadinessCard);
    f.componentRef.setInput('assetId', 'a1');
    f.componentRef.setInput('status', 'out_of_service');
    f.detectChanges();
    document.body.appendChild(f.nativeElement as HTMLElement);
    (await request(http, '/api/v1/assets/a1/return-readiness')).flush(view as object);
    await settle(f);
    return { el: f.nativeElement as HTMLElement, f };
  }

  it('control: the global stylesheet is loaded and a plain ww-chip outside the card still resolves to nowrap (the check reads the cascade)', () => {
    const probe = document.createElement('span');
    probe.className = 'ww-chip ww-chip--success';
    document.body.appendChild(probe);
    expect(winningWhiteSpace(probe)).toBe('nowrap');
    probe.remove();
  });

  it('the Ready chip and every confirmation chip of the card wrap (white-space not nowrap or pre)', async () => {
    const { el } = await mount(READY);
    const chips = [...el.querySelectorAll('[data-testid="readiness"] .ww-chip')];
    expect(chips.length).toBe(3); // two confirmations and the ready chip
    for (const chip of chips) expect({ text: (chip.textContent ?? '').trim(), whiteSpace: winningWhiteSpace(chip) }).toEqual({ text: (chip.textContent ?? '').trim(), whiteSpace: expect.not.stringMatching(/^(nowrap|pre)$/) });
    (el as HTMLElement).remove();
  });

  it('the Not ready chip wraps too (same markup)', async () => {
    const { el } = await mount({ ...READY, confirmations: [], missingConfirmations: [], ready: false });
    const chip = el.querySelector('[data-testid="readiness-ready"] .ww-chip')!;
    expect(chip).not.toBeNull();
    expect(winningWhiteSpace(chip)).not.toMatch(/^(nowrap|pre)$/);
    (el as HTMLElement).remove();
  });

  it('the card and its chips carry no fixed width wider than the phone', async () => {
    const { el } = await mount(READY);
    const card = el.querySelector('[data-testid="readiness"]') as HTMLElement;
    for (const node of [card, ...card.querySelectorAll<HTMLElement>('*')]) {
      for (const prop of ['width', 'min-width']) {
        const v = /^(\d+(?:\.\d+)?)px$/.exec(node.style.getPropertyValue(prop));
        expect(v ? Number(v[1]) : 0).toBeLessThanOrEqual(320);
      }
    }
    (el as HTMLElement).remove();
  });
});
