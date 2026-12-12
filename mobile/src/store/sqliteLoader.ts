// Web/default resolution of the sqlite loader: Metro bundles THIS file for the web target, so expo-sqlite (and its
// wasm worker) never enters the web bundle. The native bundle resolves sqliteLoader.native.ts instead.
import type { LocalStore } from './types';

export function makeSqliteStore(_o?: { userId?: string }): LocalStore {
  throw new Error('The sqlite store exists on native builds only; the web test target uses the IndexedDB store.');
}
