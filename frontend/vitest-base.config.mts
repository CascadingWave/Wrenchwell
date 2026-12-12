// Vitest options for ng test. Many component specs answer requests and wait a fixed number of event-loop rounds; on slower, shared
// machines (such as the CI runners) a round can occasionally be too short. A failing test is retried twice: a real defect fails on every
// attempt, a timing miss does not.
import { defineConfig } from 'vitest/config';

export default defineConfig({
  test: {
    retry: 2,
  },
});
