// Run 8 MR8-11 (D6): one factory picks the implementation - Jest gets the memory store, the web test target gets
// IndexedDB + WebCrypto, native gets expo-sqlite with SQLCipher. The sqlite module is only imported on native so
// nothing expo-native loads under Jest or in the browser.
// R4b K8-63(4) WORKSTATION PARTITIONS: with a userId the factory opens THAT user's own LocalStore (native: a separate
// encrypted sqlite file named by the user id with its own keystore key; web: a separate keyed IndexedDB; Jest: one
// MemoryStore per userId for the process, so a user returns to their data). Without one the personal store is unchanged.
import { Platform } from 'react-native';
import type { LocalStore } from './types';
import { MemoryStore } from './memory';

const jestPartitions = new Map<string, MemoryStore>();

export async function createStoreAsync(o?: { userId?: string }): Promise<LocalStore> {
  const userId = o?.userId;
  if (process.env.JEST_WORKER_ID !== undefined || process.env.NODE_ENV === 'test') {
    if (userId === undefined) return new MemoryStore();
    let partition = jestPartitions.get(userId);
    if (partition === undefined) {
      partition = new MemoryStore();
      jestPartitions.set(userId, partition);
    }

    return partition;
  }

  if (Platform.OS === 'web') {
    const { WebStore } = require('./web') as typeof import('./web'); // lazy CJS require (Jest-safe)
    return new WebStore({ userId });
  }

  // the platform-extension shim keeps expo-sqlite (and its wasm worker) OUT of the web bundle: Metro resolves
  // sqliteLoader.native.ts on native and sqliteLoader.ts (which never imports sqlite) on web
  const { makeSqliteStore } = require('./sqliteLoader') as typeof import('./sqliteLoader');
  return makeSqliteStore({ userId });
}
