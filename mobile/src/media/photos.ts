// Run 8 R3a MOB-11 (D27, D29, R8-35): photo rules on the device. Compression to a 1600 px long edge at JPEG 0.7
// targeting at most 1.5 MB (never upscaled); at most 10 photos per record; the daily upload quota pauses NEW
// uploads with the exact wording - it never discards and never touches the queue. The numbers are the conservative
// defaults of R8-35, to confirm with a practitioner.
export function compressionPlan(width: number, height: number, bytes: number):
  { longEdge: number; quality: number; targetMaxBytes: number } {
  const sourceLongEdge = Math.max(width, height);
  void bytes; // the plan is size-driven by dimensions; the byte target caps the encoder output
  return { longEdge: Math.min(1_600, sourceLongEdge), quality: 0.7, targetMaxBytes: 1_572_864 };
}

const MaxPhotosPerRecord = 10;

export function canAddPhoto(countOnRecord: number): { allowed: true } | { allowed: false; message: string } {
  return countOnRecord >= MaxPhotosPerRecord
    ? { allowed: false, message: 'Up to 10 photos per record' }
    : { allowed: true };
}

export function quotaState(usedBytesToday: number, quotaMb: number): { state: 'ok' } | { state: 'paused'; message: string } {
  return usedBytesToday >= quotaMb * 1_048_576
    ? { state: 'paused', message: 'Photo upload paused: daily limit' }
    : { state: 'ok' };
}
