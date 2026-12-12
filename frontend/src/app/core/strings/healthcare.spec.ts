import * as strings from './healthcare';

/**
 * Run 13b R1 (QA, red first; HCF-08-AC4, HCF-10-AC3, HR1, HR27, HR29): the Healthcare UI strings carry no claim word ("compliant",
 * "complies", "compliance status", "passed survey", "covered by waiver"), no 482.x section number and no NFPA number (ruling RS-17: none
 * outside a citation, and the UI has no citation), and no key names patient data (patient, mrn, medical_record, dob, birth, ssn, diagnos,
 * insurance). Planted controls prove the walker can fail.
 */
const CLAIMS = ['compliant', 'complies', 'compliance status', 'passed survey', 'covered by waiver'];
const SECTION = /\b482\.\d+/;
const NFPA = /NFPA\s*\d+/i;
const PATIENT = /patient|mrn|medical_record|(^|[_.])dob([_.]|$)|birth|(^|[_.])ssn([_.]|$)|diagnos|insurance/i;

function findings(value: unknown, path = ''): string[] {
  if (typeof value === 'string') {
    const out: string[] = [];
    for (const w of CLAIMS) if (value.toLowerCase().includes(w)) out.push(`${path}: claim "${w}"`);
    if (SECTION.test(value)) out.push(`${path}: 482 section number`);
    if (NFPA.test(value)) out.push(`${path}: NFPA number`);
    return out;
  }
  if (Array.isArray(value)) return value.flatMap((v, i) => findings(v, `${path}[${i}]`));
  if (value && typeof value === 'object') {
    return Object.entries(value as Record<string, unknown>).flatMap(([k, v]) => [
      ...(PATIENT.test(k) ? [`${path}.${k}: patient-data key`] : []),
      ...findings(v, path ? `${path}.${k}` : k),
    ]);
  }
  return [];
}

describe('Run 13b R1 healthcare strings (HCF-08-AC4, HR27, HR29)', () => {
  it('HCF08_AC4_GivenHealthcareStrings_WhenScanned_ThenNoClaimNoSectionNoPatientKey', () => {
    expect(findings(strings)).toEqual([]);
  });

  it('HCF08_AC4_Control_GivenPlantedStrings_WhenScanned_ThenEachFound', () => {
    const hits = findings({ a: 'Your hospital is compliant', b: 'see 482.41(b)(8)', c: 'NFPA 101 section 19.7.3', patient_name: 'x' });
    expect(hits.some((h) => h.includes('claim "compliant"'))).toBe(true);
    expect(hits.some((h) => h.includes('482 section number'))).toBe(true);
    expect(hits.some((h) => h.includes('NFPA number'))).toBe(true);
    expect(hits.some((h) => h.includes('patient-data key'))).toBe(true);
  });

  it('HCF06_GivenNoticeCode_WhenRead_ThenItIsTheShippedNotice', () => {
    expect(strings.HEALTHCARE_NOTICE).toBe('healthcare_applicability');
  });
});
