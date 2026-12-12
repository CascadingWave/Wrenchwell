// Native resolution of the sqlite loader (Metro platform extension): the only import path to the sqlite store, so
// the web bundle never sees expo-sqlite. sqlite.ts itself lazy-requires expo-sqlite inside open(), so loading this
// module under Jest (which resolves .native) touches nothing expo-native.
import { SqliteStore } from './sqlite';
import type { LocalStore } from './types';

/** K8-63(4): with a userId, that workstation profile's own encrypted file and key. */
export function makeSqliteStore(o?: { userId?: string }): LocalStore {
  return new SqliteStore(o);
}
