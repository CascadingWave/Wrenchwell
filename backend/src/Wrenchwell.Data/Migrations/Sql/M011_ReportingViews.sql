-- M011 Reporting views (PDM section 12). Hand-written; every view is security_invoker so RLS of the caller applies.
CREATE VIEW reporting.v_data_quality_open WITH (security_invoker = true) AS
  SELECT d.org_id, d.id, d.kind, d.subject_type, d.subject_id, d.detected_at, d.detected_by_kind, d.detail, d.status
  FROM app.data_quality_item d
  WHERE d.status = 'open';

CREATE VIEW reporting.v_audit_chain_health WITH (security_invoker = true) AS
  SELECT h.org_id, h.last_seq, h.updated_at AS last_event_at,
         s.seal_date AS last_seal_date, s.last_seq AS last_sealed_seq,
         v.verified_at AS last_verified_at, v.result AS last_verification_result, v.break_seq
  FROM audit.audit_chain_head h
  LEFT JOIN LATERAL (SELECT * FROM audit.audit_chain_seal s WHERE s.org_id = h.org_id ORDER BY s.seal_date DESC LIMIT 1) s ON true
  LEFT JOIN LATERAL (SELECT * FROM audit.audit_chain_verification v WHERE v.org_id = h.org_id ORDER BY v.verified_at DESC LIMIT 1) v ON true;

-- records whose retention has expired (eligible, kept) and that no active hold covers
CREATE VIEW rules.v_purge_candidates WITH (security_invoker = true) AS
  SELECT s.org_id, s.record_type_id, r.code AS record_type_code, s.record_id, s.retain_until, s.status
  FROM rules.retention_stamp s
  JOIN rules.record_type r ON r.id = s.record_type_id
  WHERE s.status = 'eligible_kept'
    AND NOT EXISTS (SELECT 1 FROM rules.legal_hold h WHERE h.org_id = s.org_id AND h.released_at IS NULL
      AND ((h.scope_kind IN ('record', 'asset', 'user') AND h.scope_record_id = s.record_id)
        OR (h.scope_kind = 'record_type_range' AND h.scope_record_type_id = s.record_type_id)));

REVOKE ALL ON reporting.v_data_quality_open, reporting.v_audit_chain_health, rules.v_purge_candidates FROM PUBLIC;
GRANT SELECT ON reporting.v_data_quality_open, reporting.v_audit_chain_health, rules.v_purge_candidates TO ww_app;
