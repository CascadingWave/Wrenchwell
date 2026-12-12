import { SIGNING_ROUTE_PATTERNS, isSigningRoute } from './client-clock';

/**
 * Run 15 Gate 4, the orchestrator's R3-R7 review finding 4 (OR37-4), red first: every backend POST that runs a signing ceremony carries the
 * device-time headers (REC-41). The backend routes found by tracing every caller of SignatureService, RecordSignatureService, RecordSigningCore,
 * CertificationService, PermitSigning, PackAddendumSigning and ProcedureHeaders.SignRevisionAsync to its endpoint map; the remote impairment
 * signature sits under the /healthcare group. Synthetic paths only.
 */
describe('Run 15 G4 OR37-4 signing routes carry the device time', () => {
  it('OR37_4_EverySigningPost_IsASigningRoute', () => {
    const signing = [
      '/api/v1/healthcare/impairments/i1/sign-remote',
      '/api/v1/pack-records/r1/addenda',
      '/api/v1/fleet/dvir',
      '/api/v1/fleet/dvir/d1/reviews',
      '/api/v1/fleet/dvir/d1/certifications',
      '/api/v1/documents/doc1/revisions/2/approve',
      '/api/v1/pack-records/r1/sign',
      '/api/v1/pack-records/r1/signatures',
      '/api/v1/signatures',
      '/api/v1/work-orders/w1/closeout',
      '/api/v1/work-orders/w1/verify',
      '/api/v1/work-orders/w1/verify-remote',
      '/api/v1/work-orders/w1/return-to-service',
      '/api/v1/work-orders/w1/addenda',
      '/api/v1/work-orders/w1/correction-requests/c1/file',
      '/api/v1/certifications',
      '/api/v1/permits/p1/slots/2/sign',
    ];
    for (const url of signing) expect(`${url} ${isSigningRoute('POST', url)}`).toBe(`${url} true`);
    expect(SIGNING_ROUTE_PATTERNS).toContain('^/healthcare/impairments/[^/]+/sign-remote$');
  });

  it('OR37_4_NonSigningNeighbours_AreNot', () => {
    for (const url of [
      '/api/v1/healthcare/impairments/i1/restoration',
      '/api/v1/fleet/dvir/mine',
      '/api/v1/fleet/dvir/start/a1',
      '/api/v1/pack-records/r1/addenda/a1/attachments',
      '/api/v1/documents/doc1/revisions',
      '/api/v1/impairments/i1/sign-remote',
    ]) expect(`${url} ${isSigningRoute('POST', url)}`).toBe(`${url} false`);
    expect(isSigningRoute('GET', '/api/v1/fleet/dvir')).toBe(false);
  });
});
