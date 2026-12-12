// Run 8 D7 / MR8-11-AC2 (QA Engineer, tests-first): per-file AES-GCM. The file key is random per file and wrapped by
// the store key; the plaintext never appears in the cipher bytes; a wrong store key cannot unwrap.
import { decryptFile, encryptFile, TestKeyHex } from '../keys';

const Sentinel = 'SENTINEL-7731';

function bytesOf(text: string): Uint8Array {
  return new TextEncoder().encode(text);
}

function asText(bytes: Uint8Array): string {
  return new TextDecoder().decode(bytes);
}

describe('per-file encryption (D7)', () => {
  test('roundtrip: encrypt then decrypt returns the exact bytes', () => {
    const plain = bytesOf(`photo bytes with ${Sentinel} inside`);
    const file = encryptFile(plain, TestKeyHex);
    expect(asText(decryptFile(file, TestKeyHex))).toBe(`photo bytes with ${Sentinel} inside`);
  });

  test('AC2: the sentinel is not readable in the stored cipher or the wrapped key', () => {
    const file = encryptFile(bytesOf(Sentinel), TestKeyHex);
    // the raw cipher bytes decoded as text must not contain the sentinel
    expect(asText(file.cipher)).not.toContain(Sentinel);
    // nor any hex spelling of it inside the serialized envelope fields
    const sentinelHex = [...bytesOf(Sentinel)].map(b => b.toString(16).padStart(2, '0')).join('');
    expect(file.wrappedKey + file.iv).not.toContain(sentinelHex);
  });

  test('a wrong store key fails to decrypt (never silently wrong bytes)', () => {
    const file = encryptFile(bytesOf('private note'), TestKeyHex);
    const wrongKey = 'ff'.repeat(32);
    expect(() => decryptFile(file, wrongKey)).toThrow(); // GCM authentication fails
  });

  test('two encryptions of the same bytes differ (fresh per-file key and iv every time)', () => {
    const plain = bytesOf('same bytes');
    const a = encryptFile(plain, TestKeyHex);
    const b = encryptFile(plain, TestKeyHex);
    expect(a.iv).not.toBe(b.iv);
    expect(a.wrappedKey).not.toBe(b.wrappedKey);
    expect(asText(a.cipher)).not.toBe(asText(b.cipher));
    // and both still decrypt to the same plaintext
    expect(asText(decryptFile(a, TestKeyHex))).toBe('same bytes');
    expect(asText(decryptFile(b, TestKeyHex))).toBe('same bytes');
  });

  test('a tampered cipher is refused (GCM integrity)', () => {
    const file = encryptFile(bytesOf('tamper me'), TestKeyHex);
    const tampered = { ...file, cipher: file.cipher.slice() };
    tampered.cipher[0] = tampered.cipher[0] ^ 0xff;
    expect(() => decryptFile(tampered, TestKeyHex)).toThrow();
  });
});
