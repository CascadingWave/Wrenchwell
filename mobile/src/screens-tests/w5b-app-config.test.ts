// Run 8 WIRING ROUND W5b (QA Engineer, tests first, RED): K8-100 "iOS permission strings for local authentication
// (NSFaceIDUsageDescription) and notifications config plugins". Jest, because no browser reaches the native build's
// Info.plist; this reads the app config the native build is made from (mobile/app.json).
// Both libraries are dependencies (expo-local-authentication 58.0.3 - R5b biometric unlock; expo-notifications 58.1.9 - R4b
// push), but app.json's "plugins" names neither: an iOS build has NO NSFaceIDUsageDescription, so iOS refuses Face ID (the
// R5b biometric unlock cannot work on an iPhone), and the notifications plugin's native set-up never runs.
// Contract: plugins holds ["expo-local-authentication", { "faceIDPermission": "<plain-language reason>" }] (or the string
// is set directly as ios.infoPlist.NSFaceIDUsageDescription), and "expo-notifications" (bare or with options).
// A real build on a device stays owed (Gate 5): this pins the config only.
import { readFileSync } from 'node:fs';
import { join } from 'node:path';

type Plugin = string | [string, Record<string, unknown>?];
type AppJson = { expo: { plugins?: Plugin[]; ios?: { infoPlist?: Record<string, unknown> } } };

const app = JSON.parse(readFileSync(join(__dirname, '..', '..', 'app.json'), 'utf8')) as AppJson;
const plugins = app.expo.plugins ?? [];
const named = (name: string) => plugins.find(p => (typeof p === 'string' ? p : p[0]) === name);

describe('W5b-J3 iOS permission strings and config plugins (K8-100)', () => {
  test('Face ID: the expo-local-authentication plugin gives a faceIDPermission (-> NSFaceIDUsageDescription)', () => {
    const plugin = named('expo-local-authentication');
    const fromPlugin = Array.isArray(plugin) ? plugin[1]?.['faceIDPermission'] : undefined;
    const direct = app.expo.ios?.infoPlist?.['NSFaceIDUsageDescription'];
    const text = typeof fromPlugin === 'string' ? fromPlugin : direct;
    expect(plugin ?? direct).toBeDefined(); // app.json names the expo-local-authentication plugin (or sets NSFaceIDUsageDescription)
    expect(typeof text).toBe('string'); // a Face ID usage string is set
    expect((text as string).trim().length).toBeGreaterThan(10); // the Face ID usage string says why, in words
  });

  test('notifications: the expo-notifications config plugin is listed', () => {
    expect(named('expo-notifications')).toBeDefined(); // app.json plugins lists "expo-notifications"
  });
});
