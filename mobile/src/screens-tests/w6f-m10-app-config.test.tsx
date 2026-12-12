// Run 8 GATE 4 FIX ROUND W6-F (QA Engineer, tests first, RED): K8-109 M10 (CSE MR8-26, Info). app.json leaves Android backup ON
// (the OS may copy app data off the phone into a cloud backup) and the PRODUCTION build profile ships under the development app id
// "com.wrenchwell.technician.dev" (app.json:11,15; eas.json "production" sets no variant). Jest, because no browser reaches a native
// build: this reads the config the native build is made from (W5b-J3 pattern).
// CONTRACT (for the implementer):
//   - app.json expo.android.allowBackup === false;
//   - the production app id comes from the build profile: eas.json build.production.env names the variant (e.g. APP_VARIANT), and
//     an app.config.js|ts resolves, with THAT env, an android.package and ios.bundleIdentifier with no ".dev" suffix; the
//     development profile keeps the ".dev" id (so a dev build never replaces the store app).
import { existsSync, readFileSync } from 'node:fs';
import { join } from 'node:path';

const root = join(__dirname, '..', '..');
type Expo = { android?: { package?: string; allowBackup?: boolean }; ios?: { bundleIdentifier?: string } };
const appJson = JSON.parse(readFileSync(join(root, 'app.json'), 'utf8')) as { expo: Expo };
const eas = JSON.parse(readFileSync(join(root, 'eas.json'), 'utf8')) as { build: Record<string, { env?: Record<string, string> }> };

/** The app config Expo resolves for a build profile: app.config.(js|ts) called with app.json's expo block, under the profile's env. */
function resolvedFor(profile: string): Expo {
  const file = ['app.config.js', 'app.config.ts'].map(f => join(root, f)).find(f => existsSync(f));
  if (file === undefined) return appJson.expo; // no dynamic config: every profile gets app.json as it is
  const saved = { ...process.env };
  try {
    Object.assign(process.env, eas.build[profile]?.env ?? {});
    let out: Expo | undefined;
    jest.isolateModules(() => {
      // eslint-disable-next-line @typescript-eslint/no-require-imports
      const mod = require(file) as { default?: unknown } | ((...a: unknown[]) => unknown);
      const fn = (typeof mod === 'function' ? mod : (mod as { default?: unknown }).default) as unknown;
      const ctx = { config: appJson.expo };
      const value = typeof fn === 'function' ? fn(ctx) : fn;
      out = ((value as { expo?: Expo }).expo ?? value) as Expo;
    });
    return out!;
  } finally {
    process.env = saved;
  }
}

describe('W6f M10: Android backup off and the production build on the production app id (K8-109 M10)', () => {
  test('app.json android.allowBackup is false', () => {
    expect(appJson.expo.android?.allowBackup).toBe(false); // RED today: not set (Android defaults backup ON)
  });

  test('the production build profile resolves the production app id (no ".dev"), the development profile keeps ".dev"', () => {
    const prod = resolvedFor('production');
    // the exact production id is the Orchestrator's to name; pinned: the Wrenchwell technician id WITHOUT the ".dev" suffix
    expect(prod.android?.package).toMatch(/^com\.wrenchwell\.technician/);
    expect(prod.android?.package).not.toMatch(/\.dev$/); // RED today: com.wrenchwell.technician.dev
    expect(prod.ios?.bundleIdentifier).not.toMatch(/\.dev$/);
    const dev = resolvedFor('development');
    expect(dev.android?.package).toBe('com.wrenchwell.technician.dev');
    expect(prod.android?.allowBackup ?? appJson.expo.android?.allowBackup).toBe(false);
  });
});
