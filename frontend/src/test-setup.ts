// Vitest setup for ng test: slower machines (such as the shared CI runners) need more than the 5 s default per test.
import { vi } from 'vitest';

vi.setConfig({ testTimeout: 30000, hookTimeout: 30000 });
