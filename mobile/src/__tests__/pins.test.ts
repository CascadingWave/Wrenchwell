// MOB-01-AC1 / R8-01: every dependency is pinned EXACTLY (no ^, ~ or range) and the project stays independent
// (no file: or workspace link to another package of this repository).
import * as fs from 'node:fs';
import * as path from 'node:path';

type PackageJson = { dependencies?: Record<string, string>; devDependencies?: Record<string, string> };

test('every dependency in package.json is an exact version (R8-01)', () => {
  const pkg = JSON.parse(fs.readFileSync(path.join(__dirname, '..', '..', 'package.json'), 'utf8')) as PackageJson;
  const all = { ...pkg.dependencies, ...pkg.devDependencies };
  const offenders = Object.entries(all).filter(([, v]) => !/^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$/.test(v));
  expect(offenders).toEqual([]);
});

test('no link to another package of this repository (independent npm project)', () => {
  const pkg = JSON.parse(fs.readFileSync(path.join(__dirname, '..', '..', 'package.json'), 'utf8')) as PackageJson;
  const all = Object.values({ ...pkg.dependencies, ...pkg.devDependencies });
  expect(all.filter(v => v.startsWith('file:') || v.startsWith('link:') || v.startsWith('workspace:'))).toEqual([]);
});
