import { en } from '../../core/i18n';

/**
 * Run 7 R2b, CO-R7-19 AC1 (G3 / R1b-2 / RR-9): the approve-override dialog said "back-stamps existing records", while the engine
 * (RetentionService.BackStampAsync) stamps only records with no stamp yet, only for trigger events read from a column (created, or
 * deactivated for users), under the policy in force on the record's own date, and never changes an existing stamp. Ruling: fix
 * the wording, engine unchanged. Contract (the wording lives in one place, en.policyDetail.approveBody, used by the dialog in
 * features/records/retention.ts): the body no longer makes the unqualified claim and states the three limits:
 *  1. it applies to records whose event falls on or after the effective date;
 *  2. only records with no retention date yet whose date comes from when they were created (or a user was deactivated) are
 *     stamped now; older records no policy covered stay unstamped and are kept;
 *  3. records already stamped keep their date, which is never shortened.
 * The phrase checks are deliberately loose (word stems), so the Developer's final plain-language wording is not over-fitted.
 */
type Fs = { readFileSync(p: string, enc: 'utf8'): string; existsSync(p: string): boolean };
const proc = (globalThis as unknown as { process: { cwd(): string; getBuiltinModule(m: string): unknown } }).process;
const fs = proc.getBuiltinModule('node:fs') as Fs;

function appDir(): string {
  for (const p of [`${proc.cwd()}/src/app`, `${proc.cwd()}/frontend/src/app`]) if (fs.existsSync(`${p}/features`)) return p;
  throw new Error(`src/app folder not found from ${proc.cwd()}`);
}

describe('CO-R7-19 AC1 approve-override dialog wording matches the engine', () => {
  const body = en.policyDetail.approveBody;

  it('CO_R7_19_AC1_GivenApproveBody_WhenRead_ThenNoUnqualifiedBackStampClaim', () => {
    expect(body, 'RED today: the body claims it back-stamps existing records').not.toMatch(/back-stamps existing records/i);
  });

  it('CO_R7_19_AC1_GivenApproveBody_WhenRead_ThenLimit1EventOnOrAfterEffectiveDate', () => {
    expect(body).toMatch(/on or after (its|the) effective date/i);
  });

  it('CO_R7_19_AC1_GivenApproveBody_WhenRead_ThenLimit2OnlyUnstampedCreatedOrDeactivated', () => {
    expect(body).toMatch(/no retention date/i);
    expect(body).toMatch(/creat/i);
    expect(body).toMatch(/deactivat/i);
    expect(body, 'older records no policy covered are kept').toMatch(/kept/i);
  });

  it('CO_R7_19_AC1_GivenApproveBody_WhenRead_ThenLimit3ExistingStampsKeepTheirDate', () => {
    expect(body).toMatch(/already stamped keep (their|its) (date|retain-until)/i);
    expect(body).toMatch(/never shortened/i);
  });

  it('CO_R7_19_AC1_GivenRetentionDialog_WhenRead_ThenUsesTheOneString', () => {
    const src = fs.readFileSync(`${appDir()}/features/records/retention.ts`, 'utf8');
    expect(src).toContain('en.policyDetail.approveBody');
    expect(src).not.toMatch(/back-stamps existing records/i);
  });
});
