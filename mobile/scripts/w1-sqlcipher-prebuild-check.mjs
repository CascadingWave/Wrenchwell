#!/usr/bin/env node
// Run 8 WIRING ROUND W1 (QA Engineer, RED): D6 / MR8-11-AC2 build check - the NATIVE store must be SQLCipher.
//
// store/sqlite.ts issues "PRAGMA key", but a stock expo-sqlite build links plain SQLite and the PRAGMA is a silent no-op
// (K8-85 item 2). expo-sqlite links SQLCipher only when its config plugin is given useSQLCipher, which the plugin writes as
// a build property (node_modules/expo-sqlite/plugin/build/withSQLite.js):
//   android: android/gradle.properties   expo.sqlite.useSQLCipher=true
//   ios:     ios/Podfile.properties.json "expo.sqlite.useSQLCipher": "true"
// The check works in a TEMPORARY COPY of mobile/ (never the repo tree; the copy is deleted afterwards, the repo's
// node_modules is reached through a directory link that is unlinked first). Default mode: `expo config --type introspect`
// - the same config plugins and base mods prebuild runs, evaluated without writing native files - asserting that
// _internal.modResults.android.gradleProperties holds {type:'property', key:'expo.sqlite.useSQLCipher', value:'true'}.
// With --prebuild it runs `expo prebuild --platform android --no-install` and asserts the line in android/gradle.properties
// (at W1 on this machine the full prebuild did not finish within 300 s at its "Running prebuild" step, so introspect is the
// default). Exit 0 = SQLCipher enabled; exit 1 = not enabled (RED today: app.json has no ["expo-sqlite", {"useSQLCipher":
// true}] plugin entry); exit 2 = the check itself could not run (reason printed).
//
// Usage (from mobile/):  node scripts/w1-sqlcipher-prebuild-check.mjs [--prebuild]
import { spawnSync } from 'node:child_process';
import { cpSync, existsSync, lstatSync, mkdtempSync, readFileSync, rmSync, symlinkSync, unlinkSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const mobile = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const Skip = new Set(['node_modules', 'dist', '.expo', 'android', 'ios', '.claude', '.vscode', '__fault__', 'web-build']);
const temp = mkdtempSync(join(tmpdir(), 'ww-w1-prebuild-'));
const work = join(temp, 'mobile');
const linkPath = join(work, 'node_modules');
let code = 2;

function cleanup() {
  try {
    if (existsSync(linkPath) && lstatSync(linkPath).isSymbolicLink()) unlinkSync(linkPath); // the link only, never its target
  } catch (e) {
    console.error(`could not unlink ${linkPath}: ${e.message} - NOT deleting ${temp} (remove it by hand, the link first)`);
    return;
  }
  rmSync(temp, { recursive: true, force: true });
}

function tail(text) {
  return (text || '').split('\n').slice(-25).join('\n');
}

try {
  cpSync(mobile, work, { recursive: true, filter: src => !Skip.has(src.slice(mobile.length + 1).split(/[\\/]/)[0]) });
  symlinkSync(join(mobile, 'node_modules'), linkPath, 'junction');
  const cli = join(mobile, 'node_modules', 'expo', 'bin', 'cli');
  const env = { ...process.env, CI: '1', EXPO_NO_TELEMETRY: '1', EXPO_NO_GIT_STATUS: '1', EXPO_OFFLINE: '1' };
  let value; // the expo.sqlite.useSQLCipher value of the generated Android config (undefined = no such property)
  if (process.argv.includes('--prebuild')) {
    const run = spawnSync(process.execPath, [cli, 'prebuild', '--platform', 'android', '--no-install'], { cwd: work, encoding: 'utf8', env, timeout: 300_000 });
    const props = join(work, 'android', 'gradle.properties');
    if (run.status !== 0 || !existsSync(props)) {
      throw new Error(`prebuild did not produce ${props} (exit ${run.status}${run.error ? `, ${run.error.message}` : ''})\n${tail(run.stderr || run.stdout)}`);
    }
    const line = readFileSync(props, 'utf8').split(/\r?\n/).find(l => l.trim().startsWith('expo.sqlite.useSQLCipher'));
    value = line === undefined ? undefined : line.split('=').slice(1).join('=').trim();
  } else {
    const run = spawnSync(process.execPath, [cli, 'config', '--type', 'introspect', '--json'],
      { cwd: work, encoding: 'utf8', env, timeout: 120_000, maxBuffer: 64 * 1024 * 1024 });
    if (run.status !== 0) throw new Error(`expo config --type introspect failed (exit ${run.status}${run.error ? `, ${run.error.message}` : ''})\n${tail(run.stderr)}`);
    const props = JSON.parse(run.stdout)?._internal?.modResults?.android?.gradleProperties;
    if (!Array.isArray(props)) throw new Error('introspect gave no _internal.modResults.android.gradleProperties');
    value = props.find(p => p?.type === 'property' && p.key === 'expo.sqlite.useSQLCipher')?.value;
  }

  if (value === 'true') {
    console.log('D6 OK: the generated Android build property expo.sqlite.useSQLCipher=true (expo-sqlite links SQLCipher)');
    code = 0;
  } else {
    console.error(`D6 RED: the generated Android gradle.properties ${value === undefined ? 'has NO expo.sqlite.useSQLCipher property' : `has expo.sqlite.useSQLCipher=${value}`} - ` +
      'the native store links plain SQLite and PRAGMA key is a no-op. Expected: app.json plugins ["expo-sqlite", {"useSQLCipher": true}].');
    code = 1;
  }
} catch (e) {
  console.error(`the check could not run: ${e.message}`);
  code = 2;
} finally {
  cleanup();
}

process.exit(code);
