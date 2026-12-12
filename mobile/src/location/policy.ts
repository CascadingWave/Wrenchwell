// Run 8 R3a MOB-16 (PLT-63, R8-39): location is a ONE-SHOT read on a user action with "when in use" permission -
// never on a timer, never in the background, never requested without the tap. A denial degrades kindly ("pick a
// site from the list"); a coordinate is only ever stored if the user saves it with a record. Run 8 ships NO
// tracking setting; the manifests declare no background location (pinned by the manifest test).
export async function oneShotLocation(o: {
  userAction: boolean;
  request: () => Promise<'granted' | 'denied'>;
  read: () => Promise<{ latitude: number; longitude: number }>;
}): Promise<{ ok: true; coords: { latitude: number; longitude: number } } | { ok: false; message: string }> {
  if (!o.userAction) {
    // MOB-16-AC1: without the tap, NOTHING is requested and NOTHING is read
    return { ok: false, message: 'Location is used only when you ask for it.' };
  }

  if (await o.request() !== 'granted') {
    return { ok: false, message: 'Location is off. Pick a site from the list' };
  }

  return { ok: true, coords: await o.read() }; // exactly one read
}
