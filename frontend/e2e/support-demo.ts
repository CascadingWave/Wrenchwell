import { appendFileSync, existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { Page } from '@playwright/test';

// Narrated demo output shared by every @demo spec (the standing foundation demo, then the steps of each run walkthrough spec run in the same invocation).
// A no-op unless WW_DEMO_OUT is set (a folder outside the repo). When set, each narrate() call appends "n. title: narration" and a full-page
// screenshot to WW_DEMO_OUT/<stamp>/narration.md. The step number lives in a counter file in that folder, so numbering continues across
// spec files run in one invocation with --workers=1 (and survives a worker restart). <stamp> is WW_DEMO_STAMP when the runner sets it
// (one folder per run), else one stamp per worker process. Never asserts and never changes the flow: it only reads the page.

const fallbackStamp = new Date().toISOString().replace(/[:.]/g, '-');

/** True when the narrated demo output is on (WW_DEMO_OUT set). */
export const demoOn = (): boolean => !!process.env['WW_DEMO_OUT'];

/** The output folder of this run (created with its narration.md header on first use), or null when demo output is off. */
export function demoDir(): string | null {
  const root = process.env['WW_DEMO_OUT'];
  if (!root) return null;
  const stamp = process.env['WW_DEMO_STAMP'] || fallbackStamp;
  const dir = join(root, stamp);
  mkdirSync(dir, { recursive: true });
  const md = join(dir, 'narration.md');
  if (!existsSync(md)) writeFileSync(md, `# Wrenchwell narrated demo (${stamp})\n\nSynthetic data only. Foundation steps first, then the steps of each walkthrough spec run with it.\n\n`);
  return dir;
}

/** Appends a plain line (a section heading or a closing note) to narration.md; a no-op when demo output is off. */
export function demoNote(text: string): void {
  const dir = demoDir();
  if (dir) appendFileSync(join(dir, 'narration.md'), `${text}\n\n`);
}

/** The next step number of this run, kept in the counter file of the output folder. */
function nextStep(dir: string): number {
  const file = join(dir, '.counter');
  const n = (existsSync(file) ? Number(readFileSync(file, 'utf8').trim()) || 0 : 0) + 1;
  writeFileSync(file, String(n));
  return n;
}

/** One narrated demo step: the line, a full-page screenshot, both appended to narration.md. A no-op unless WW_DEMO_OUT is set. */
export async function narrate(page: Page, title: string, narration: string): Promise<void> {
  const dir = demoDir();
  if (!dir) return;
  const n = nextStep(dir);
  const line = `${n}. ${title}: ${narration}`;
  console.log(line);
  const shot = `${String(n).padStart(2, '0')}-${title.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '')}.png`;
  await page.screenshot({ path: join(dir, shot), fullPage: true });
  appendFileSync(join(dir, 'narration.md'), `${line}\n\n![${title}](${shot})\n\n`);
}
