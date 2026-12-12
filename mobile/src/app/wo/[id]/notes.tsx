// Run 8 R3b scr-mob-notes (MOB-04): a note with a live character counter against the 4000-char server limit; Save
// queues one note op carrying the text (buildNoteOp refuses an over-length note before it can be queued).
// W4b (MOB-25-R8-AC1, R8-26): the half-typed note is a DRAFT in the person's own store partition (createDraftStore,
// 500 ms debounce) - it survives an app kill and is back in the field when the Notes screen opens again; a saved note
// clears it.
import { useLocalSearchParams } from 'expo-router';
import { useEffect, useRef, useState } from 'react';
import { StyleSheet, Text, TextInput, View } from 'react-native';
import { buildNoteOp } from '../../../ops/builders';
import { createDraftStore } from '../../../domain';
import { notSavedText } from '../../../queue';
import { syncWorldAsync } from '../../../sync/runtime';
import { Button } from '../../../ui/controls';
import { Color, Font, Size } from '../../../ui/tokens';

const NoteMax = 4000;

export default function Notes() {
  const { id } = useLocalSearchParams<{ id: string }>();
  const [open, setOpen] = useState(false);
  const [text, setText] = useState('');
  const [message, setMessage] = useState<string | null>(null);
  const drafts = useRef<{ drafts: ReturnType<typeof createDraftStore>; remove: () => Promise<void> } | null>(null);
  const typed = useRef(false); // the person typed before the draft was read: never overwrite what they typed
  const draftKey = `note:${String(id)}`;

  useEffect(() => {
    let alive = true;
    void (async () => {
      try {
        const { store } = await syncWorldAsync();
        const d = createDraftStore({ store, debounceMs: 500 });
        drafts.current = { drafts: d, remove: () => store.remove('draft', draftKey) };
        const kept = await d.get(draftKey);
        if (alive && !typed.current && typeof kept === 'string' && kept.length > 0) {
          setText(kept);
          setOpen(true);
        }
      } catch {
        // no store (signed out, damaged): the note simply has no draft
      }
    })();
    return () => {
      alive = false;
      void drafts.current?.drafts.flush().catch(() => undefined); // a pending keystroke batch is never lost on leaving
    };
  }, [draftKey]);

  function onText(t: string) {
    typed.current = true;
    setText(t);
    drafts.current?.drafts.set(draftKey, t);
  }

  async function saveAsync() {
    let op: ReturnType<typeof buildNoteOp>;
    try {
      op = buildNoteOp(String(id), text);
    } catch (e) {
      setMessage(e instanceof Error ? e.message : 'The note could not be saved.'); // the builder's own refusal
      return;
    }

    try {
      const { queue } = await syncWorldAsync();
      await queue.enqueue({ collection: 'note', id: op.opId, value: op.body, updatedAt: op.occurredAt }, op);
      setMessage('Saved on this device, not yet sent');
      setText('');
      setOpen(false);
      // the saved note is no draft any more
      try {
        await drafts.current?.drafts.flush();
        await drafts.current?.remove();
      } catch {
        // a draft left behind only pre-fills the next note; it is never sent
      }
    } catch (e) {
      setMessage(notSavedText(e)); // W4a: a failed or refused save says "not saved" (K8-96 6)
    }
  }

  return (
    <View style={styles.page}>
      {!open && <Button title="Add note" onPress={() => setOpen(true)} />}
      {open && (
        <View style={styles.sheet}>
          <TextInput testID="ww-note-text" accessibilityLabel="Note" style={styles.input} value={text}
            onChangeText={onText} multiline />
          <Text style={styles.counter}>{`${text.length} / ${NoteMax}`}</Text>
          <Button title="Save note" onPress={() => void saveAsync()} />
        </View>
      )}
      {message !== null && <Text style={styles.message}>{message}</Text>}
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page, padding: Size.s4, gap: Size.s3 },
  sheet: { gap: Size.s2 },
  input: {
    minHeight: Size.target * 2, borderWidth: 1, borderColor: Color.border, borderRadius: Size.radius,
    padding: Size.s3, fontSize: Font.body, color: Color.ink, backgroundColor: Color.surface, textAlignVertical: 'top',
  },
  counter: { fontSize: Font.caption, color: Color.mid, alignSelf: 'flex-end' },
  message: { fontSize: Font.body, color: Color.ink },
});
