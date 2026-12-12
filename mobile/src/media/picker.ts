// Run 8 W3 / W3b: the "From library" source of scr-mob-camera (expo-image-picker; a file input on the web target),
// shared by the Photos screen and the New request form (K8-92 (1)).
import { Platform } from 'react-native';

/** "From library": expo-image-picker (on the web target it opens a file input). Answers null when cancelled. */
export async function pickFromLibraryAsync(): Promise<{ uri: string; width?: number; height?: number; fileName?: string | null } | null> {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const Picker = require('expo-image-picker') as typeof import('expo-image-picker');
  if (Platform.OS !== 'web') {
    const permission = await Picker.requestMediaLibraryPermissionsAsync();
    if (!permission.granted) throw new Error('Allow access to photos in the phone settings to add one from the library.');
  }
  const result = await Picker.launchImageLibraryAsync({ mediaTypes: ['images'], quality: 1, exif: false, allowsMultipleSelection: false });
  if (result.canceled || result.assets === null || result.assets.length === 0) return null;
  const a = result.assets[0];
  return { uri: a.uri, width: a.width, height: a.height, fileName: a.fileName ?? null };
}

