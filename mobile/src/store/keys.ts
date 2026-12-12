// Run 8 MR8-11 / D5 / D7: store-key management and per-file encryption.
// D5 (RS): the store key is a random 256-bit value in the platform keystore - NOT biometric-bound and NOT
// PIN-wrapped, so a re-enrolled fingerprint or a forgotten PIN never destroys unsynced entries.
// D7 (RS): photos and documents are each encrypted with AES-GCM under a random per-file key wrapped by the store key
// (@noble/ciphers, audited pure TS), on top of OS file encryption.
import { gcm } from '@noble/ciphers/aes.js';
import { bytesToHex, hexToBytes, randomBytes } from '@noble/ciphers/utils.js';

const StoreKeyName = 'ww.store.key'; // SecureStore entry (native only)

/** K8-63(4) / K8-66 (8): a workstation partition's OWN store key entry, named by the user id. */
export function partitionKeyName(userId: string): string {
  return `${StoreKeyName}.${partitionSafeId(userId)}`;
}

/** The user id as it appears in partition file, database and key names. */
export function partitionSafeId(userId: string): string {
  return userId.replace(/[^A-Za-z0-9-]/g, '');
}

export type FileCipher = { wrappedKey: string; iv: string; cipher: Uint8Array };

/** Native: the key lives in expo-secure-store (iOS Keychain WHEN_UNLOCKED_THIS_DEVICE_ONLY, Android Keystore). */
export async function nativeStoreKeyHexAsync(keyName: string = StoreKeyName): Promise<string> {
  // imported lazily so this module loads under Jest and on the web target without the native module
  // K8-63(4): a workstation profile's partition has its OWN key entry (ww.store.key.<userId>)
  const SecureStore = requireSecureStore();
  const existing = await SecureStore.getItemAsync(keyName);
  if (existing) return existing;
  const fresh = bytesToHex(randomBytes(32));
  await SecureStore.setItemAsync(keyName, fresh, {
    keychainAccessible: SecureStore.WHEN_UNLOCKED_THIS_DEVICE_ONLY, // D5: available after unlock, this device only
  });
  return fresh;
}

export async function retireNativeStoreKeyAsync(keyName: string = StoreKeyName): Promise<void> {
  const SecureStore = requireSecureStore();
  await SecureStore.deleteItemAsync(keyName);
}

/** Fixed key for the Jest memory path only; never used on a device. */
export const TestKeyHex = '00'.repeat(32);

/** Per-file encryption (D7): random file key, wrapped by the store key; AES-GCM both layers. */
export function encryptFile(bytes: Uint8Array, storeKeyHex: string): FileCipher {
  const fileKey = randomBytes(32);
  const iv = randomBytes(12);
  const cipher = gcm(fileKey, iv).encrypt(bytes);
  const wrapIv = randomBytes(12);
  const wrapped = gcm(hexToBytes(storeKeyHex), wrapIv).encrypt(fileKey);
  return { wrappedKey: bytesToHex(wrapIv) + ':' + bytesToHex(wrapped), iv: bytesToHex(iv), cipher };
}

export function decryptFile(file: FileCipher, storeKeyHex: string): Uint8Array {
  const [wrapIvHex, wrappedHex] = file.wrappedKey.split(':');
  const fileKey = gcm(hexToBytes(storeKeyHex), hexToBytes(wrapIvHex)).decrypt(hexToBytes(wrappedHex));
  return gcm(fileKey, hexToBytes(file.iv)).decrypt(file.cipher);
}

// lazy CJS require: Metro bundles it statically, Jest can mock it, and no dynamic-import callback is needed
function requireSecureStore(): typeof import('expo-secure-store') {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  return require('expo-secure-store');
}
