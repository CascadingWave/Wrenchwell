// Run 8 R3a MOB-11 (SQ-6, D7): the background photo upload queue. An upload depends ONLY on its parent record op
// being applied; at most two run at once; a lost answer retries with backoff under the SAME clientFileId (the
// server's client_file_id recognises it, MR8-10); the ORIGINAL file is kept until the upload is confirmed; a quota
// pause starts nothing new and discards nothing. tick() starts work and RETURNS - a closeout never waits here.
export type UploadPhoto = { clientFileId: string; recordOpId: string; bytes: number };

type Row = {
  photo: UploadPhoto;
  state: 'waiting' | 'uploading' | 'uploaded' | 'failed';
  attempts: number;
  originalKept: boolean;
  nextAttemptAtMs?: number;
};

const MaxInFlight = 2;
const RetryBaseMs = 60_000; // QA pin: a failed send is not retried on an immediate re-tick; 60 s later it is

export function createUploadQueue(o: {
  store?: unknown;
  send: (photo: UploadPhoto) => Promise<{ kind: 'ok' } | { kind: 'network'; error: string }>;
  isApplied: (recordOpId: string) => boolean;
  quota?: () => 'ok' | 'paused';
  now?: () => number;
  /** W3: called after every settled send (the photo service re-reads its rows then). */
  onChange?: () => void;
}) {
  const now = o.now ?? (() => Date.now());
  const rows: Row[] = [];
  let inFlight = 0;

  function startEligible(): void {
    if (o.quota?.() === 'paused') return; // D29: paused starts nothing new; the queue keeps everything
    for (const row of rows) {
      if (inFlight >= MaxInFlight) return;
      const ready = (row.state === 'waiting' || row.state === 'failed')
        && (row.nextAttemptAtMs === undefined || row.nextAttemptAtMs <= now())
        && o.isApplied(row.photo.recordOpId); // SQ-6: the parent record op, nothing else
      if (!ready) continue;
      row.state = 'uploading';
      row.attempts += 1;
      inFlight += 1;
      void o.send(row.photo).then(result => {
        inFlight -= 1;
        if (result.kind === 'ok') {
          row.state = 'uploaded';
          row.originalKept = false; // confirmed: the original may go
        } else {
          row.state = 'failed'; // retried later under the SAME clientFileId; the original stays
          row.nextAttemptAtMs = now() + RetryBaseMs * Math.min(row.attempts, 15);
        }

        startEligible(); // a freed slot pulls the next waiting photo
        o.onChange?.();
      }, () => {
        // W3: a send that THROWS is a failed attempt like any other (never a stuck slot or an unhandled rejection)
        inFlight -= 1;
        row.state = 'failed';
        row.nextAttemptAtMs = now() + RetryBaseMs * Math.min(row.attempts, 15);
        startEligible();
        o.onChange?.();
      });
    }
  }

  return {
    async enqueue(photo: UploadPhoto): Promise<void> {
      rows.push({ photo, state: 'waiting', attempts: 0, originalKept: true });
    },

    /** Starts what is eligible and RESOLVES immediately: nothing (a closeout least of all) ever waits on uploads. */
    async tick(): Promise<void> {
      startEligible();
    },

    /** W3 (scr-mob-camera Upload queue "Retry"): a failed upload is eligible NOW, under the SAME clientFileId. */
    retry(clientFileId: string): void {
      const row = rows.find(r => r.photo.clientFileId === clientFileId);
      if (row === undefined || row.state !== 'failed') return;
      row.nextAttemptAtMs = undefined;
      startEligible();
    },

    /** W3: drops a row that is not in flight (a marked-up photo replaces its unsent original). False while uploading. */
    remove(clientFileId: string): boolean {
      const at = rows.findIndex(r => r.photo.clientFileId === clientFileId);
      if (at < 0) return true;
      if (rows[at].state === 'uploading') return false;
      rows.splice(at, 1);
      return true;
    },

    async all(): Promise<Array<{ clientFileId: string; state: Row['state']; attempts: number; originalKept: boolean }>> {
      return rows.map(r => ({ clientFileId: r.photo.clientFileId, state: r.state, attempts: r.attempts, originalKept: r.originalKept }));
    },
  };
}
