import { devices } from '@playwright/test';

/**
 * Run 17 R1 (FX17-4, F1914; replaces the Run 16 FX16-4 precondition requireDemoChain): every Run 12 check that reads the data a file's chain
 * test makes (permits, procedures, inspections, cranes, lockouts, incidents, the chain's people file) runs in the demo project right after
 * that chain, in the same serial file. No spec depends on another spec or on the order of the projects: each Run 12 file makes its own data
 * and passes alone and in any order. The phone-width checks among them keep the Pixel 7 device through PHONE.
 * - afterChain('what is missing') is the assertion message of a chain-data check: one wording everywhere.
 */
export const AFTER_CHAIN_HINT = "this check runs after this file's chain test in the demo project; the chain did not leave it";

export function afterChain(what: string): string {
  return `${what}: missing - ${AFTER_CHAIN_HINT}`;
}

/** The Pixel 7 device of the phone project, usable in test.use inside a describe (defaultBrowserType cannot be set there). */
export const PHONE = (({ defaultBrowserType: _ignored, ...rest }) => rest)(devices['Pixel 7']);
