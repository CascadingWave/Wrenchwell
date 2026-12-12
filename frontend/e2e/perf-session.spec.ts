import { writeFileSync } from 'node:fs';
import { test } from '@playwright/test';
import { signIn } from './support';

// Run 7 REL-R7-1: hands the performance harness (scripts/perf/perf.ps1 -SessionCookieFile) a signed-in administrator session. Runs only
// when WW_PERF_COOKIE_OUT names the file to write (outside the repository); otherwise skipped, so the E2E chain is unchanged. The file
// holds a session cookie: it is never printed and is written only where the caller asks.
test('perf session: sign in the administrator and write the session cookie for the harness', async ({ page, context }) => {
  const out = process.env['WW_PERF_COOKIE_OUT'];
  test.skip(!out, 'WW_PERF_COOKIE_OUT is not set (only the performance harness uses this spec)');
  // Run 17 R4 (F1941): the organization and user can be named (the generated perf8 volume belongs to its own administrator); acme by default.
  // interactive: a full sign-in, so the stored session (FX17-2, WW_E2E_STATE_DIR) is fresh for scripts/perf/pageload-r17.mjs.
  await signIn(page, process.env['WW_PERF_ORG'] ?? 'acme', process.env['WW_PERF_EMAIL'] ?? 'admin@acme.test', process.env['WW_PERF_NAME'] ?? 'Avery Admin',
               undefined, { interactive: true });
  const cookies = await context.cookies();
  writeFileSync(out!, cookies.map((c) => `${c.name}=${c.value}`).join('; '), { encoding: 'utf8' });
});
