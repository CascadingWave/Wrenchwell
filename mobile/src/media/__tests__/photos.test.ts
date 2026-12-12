// Run 8 R3a MOB-11 photo rules (QA Engineer, tests first, RED until src/media/photos exists). Contract P4 in
// src/testing/r3Contract.ts. D29 quota, R8-35 numbers (conservative defaults).
// Red reason today: "not implemented: ../photos arrives in R3 (MOB-11)".
import { load, type PhotosModule } from '../../testing/r3Contract';

const P = () => load<PhotosModule>('../media/photos', 'MOB-11');

describe('MOB-11-AC1 compression plan', () => {
  test('a 4032x3024 6.2 MB photo plans a 1600 px long edge, quality 0.7, at most 1.5 MB', () => {
    expect(P().compressionPlan(4032, 3024, 6_200_000)).toEqual({ longEdge: 1600, quality: 0.7, targetMaxBytes: 1_572_864 });
  });

  test('a photo already smaller than 1600 px is never upscaled', () => {
    const plan = P().compressionPlan(800, 600, 300_000);
    expect(plan.longEdge).toBe(800);
    expect(plan.quality).toBe(0.7);
  });

  test('portrait orientation: the LONG edge is the capped one', () => {
    expect(P().compressionPlan(3024, 4032, 6_200_000).longEdge).toBe(1600);
  });
});

describe('MOB-11-AC1 photo count limit', () => {
  test('the 10th photo is allowed; the 11th is refused with "Up to 10 photos per record"', () => {
    expect(P().canAddPhoto(9)).toEqual({ allowed: true });
    expect(P().canAddPhoto(10)).toEqual({ allowed: false, message: 'Up to 10 photos per record' });
  });
});

describe('MOB-11-AC5 daily quota (negative)', () => {
  test('500 MB used today pauses uploads with "Photo upload paused: daily limit"', () => {
    expect(P().quotaState(500 * 1024 * 1024, 500)).toEqual({ state: 'paused', message: 'Photo upload paused: daily limit' });
  });

  test('below the quota the state is ok', () => {
    expect(P().quotaState(499 * 1024 * 1024, 500)).toEqual({ state: 'ok' });
  });
});
