-- M063 (Run 5 round R3, purchasing: INV-19, INV-24, INV-18, INV-22, WOM-62; Functional Spec Purchasing sections 6 to 10, 12
-- and 14; Functional Spec Inventory section 13; Run 5 Architecture Addendum D14 to D17, D6, A5, A7, RS2 to RS4, RS7; R3 build
-- contract section 1). Additive only; M001-M062 are not edited. Nothing is deleted and no existing value is rewritten.
-- Every NEW table: composite primary key (org_id, id), UUIDv7 id, every foreign key carries org_id, RLS ENABLE + FORCE with
-- ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant (tg_reject_delete, WW002), tg_reject_truncate, the common
-- audit columns, an index on every foreign key; mutable tables carry row_version with tg_bump_row_version and
-- tg_immutable_keys; append-only tables grant ww_app SELECT and INSERT only with platform.tg_reject_update (WW001). All
-- amounts are exact decimals: numeric(18,4) quantities, numeric(18,6) conversion factors, numeric(14,4) unit USD,
-- numeric(14,2) USD totals, numeric(9,4) percentages. State transitions, duty separation, tolerances and the insurance
-- check are the services' (rule data); the database keeps the who-and-when consistent with the state, the append-only rows
-- and the frozen receipt lines, and backs up the two simple duty-separation facts that need no rule data.
-- 1. app.requisition (D16): number (numbering kind requisition) unique per organization; kind standard | direct (a direct
--    requisition names its work order, ck_requisition_direct); source manual | reorder_draft (a reorder draft is standard,
--    ck_requisition_source; a system-drafted requisition is a reorder draft, ck_requisition_actor); state draft | submitted
--    | approved | rejected | changed | ordered | cancelled with the submitted / approved / ordered / rejected / cancelled
--    facts the state needs (ck_requisition_state); the approver is never the requester (ck_requisition_approver). One OPEN
--    reorder draft per site and vendor, a null vendor counting as one value (ux_requisition_reorder_draft, NULLS NOT
--    DISTINCT; F-06). requester_user_id carries no user key on purpose: a reorder draft written by the Worker job names the
--    system actor (like stock_transaction.actor_user_id). Mutable.
-- 2. app.requisition_line: line_no unique among live lines; a catalogue part, or none on a direct requisition only
--    (ck_requisition_line_part, WW001 trigger, reads the requisition kind); quantity > 0 in the purchase unit with its
--    conversion factor > 0; a reorder-suggested line names its part, and only a suggested line carries reorder evidence
--    (ck_requisition_line_reorder); one live suggested line per requisition, part and storeroom (ux_requisition_line_reorder:
--    the upsert target of IRequisitionDrafts); removed (soft) with who and when, removed_by_approver only on a removed line;
--    a removed line is final (WW001). requisition_id immutable.
-- 3. app.requisition_decision (APPEND-ONLY): approve | reject | change of one round, a reason except for approve
--    (ck_requisition_decision_reason), required level approve | administer; one decision of a kind per round and person
--    (uq_requisition_decision_round: the idempotent approve).
-- 4. app.purchase_order (D17): number (numbering kind purchase_order) unique per organization; state draft | approved | sent
--    | partially_received | received | closed | cancelled with the approved / sent / closed / cancelled who-and-when the
--    state needs (ck_purchase_order_state); sent_method printed | handed_over | emailed_outside (Wrenchwell sends nothing);
--    the ship-to storeroom belongs to the order's site (fk_purchase_order_ship_to_site). One live order per requisition,
--    vendor and ship-to storeroom (ux_purchase_order_requisition_group: the idempotent create). Mutable.
-- 5. app.purchase_order_line: line_no unique per order; traced to its requisition line; quantity ordered > 0, received and
--    short-closed >= 0; a short-close reason exactly when a quantity is short-closed (ck_purchase_order_line_short_close).
--    purchase_order_id, requisition_line_id and line_no immutable.
-- 6. app.purchase_order_revision (APPEND-ONLY): revision_no unique per order, reason 3 to 500, before / after JSON objects and
--    the totals.
-- 7. app.purchase_order_send_record (APPEND-ONLY): who recorded the send of which revision, how, and a reference that is never
--    an email address (ck_purchase_order_send_record_reference).
-- 8. app.po_receipt (APPEND-ONLY header): number (numbering kind receipt, "RCV-") unique per organization; standard (names
--    its purchase order) or direct (names its requisition, no order) (ck_po_receipt_kind); site_id snapshot (the site
--    scope of the receipt lists); the X-Client-Operation-Id idempotency key unique per organization.
-- 9. app.po_receipt_line: kind receive | return (a return names the receipt line it returns and is inserted returned with its
--    reason, ck_po_receipt_line_return); state held | accepted | returned; a held line names its hold reason over_receipt |
--    price_variance | work_order_closed and posts no ledger row (ck_po_receipt_line_hold); the decision who and when only on
--    a decided held line, and the decider is never the receiver (created_by) (ck_po_receipt_line_decided,
--    ck_po_receipt_line_decider); one line per ledger row (ux_po_receipt_line_ledger). tg_a_po_receipt_line_rules (WW001): a
--    receive line is inserted held or accepted (ck_po_receipt_line_transition); an ACCEPTED or RETURNED line is frozen
--    (ck_po_receipt_line_final) except that its ledger_transaction_id may be set once from null; a return to vendor is a NEW
--    line of kind return. Quantities, prices, part, order line and kind immutable (WW003).
-- 10. app.part_price.receipt_line_id (M062 column): the key to po_receipt_line, NOT VALID then validated.
-- 11. app.reorder_heartbeat: one row per organization (uq_reorder_heartbeat_org, the upsert target of the hourly reorder
--    job); last_run_at, last_result ok | failed | skipped, failure_code, drafts_created, worker_instance. Its own table because
--    app.pm_worker_heartbeat (M048) is the PM sweep's single row per organization with no job column.
-- Not here, by design: numbering kinds requisition, purchase_order and receipt exist since M059; permission verbs order and
-- receive exist since M059; notification types and rule data come from system-seed.json.
-- Locks: part_price (M062, empty in every environment that runs M062 and M063 together) is scanned once to validate. Every
-- other object is a new, empty table.

-- ---------------------------------------------------------------- 1. requisition (D16)
CREATE TABLE app.requisition (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  number text CHECK (char_length(number) BETWEEN 1 AND 30) NOT NULL,
  kind text DEFAULT 'standard' CHECK (kind IN ('standard','direct')) NOT NULL,
  source text DEFAULT 'manual' CHECK (source IN ('manual','reorder_draft')) NOT NULL,
  state text DEFAULT 'draft' CHECK (state IN ('draft','submitted','approved','rejected','changed','ordered','cancelled')) NOT NULL,
  requester_user_id uuid NOT NULL,
  drafted_by_actor_kind text DEFAULT 'human' CHECK (drafted_by_actor_kind IN ('human','system')) NOT NULL,
  site_id uuid NOT NULL,
  vendor_id uuid,
  work_order_id uuid,
  required_by date,
  justification text CHECK (justification IS NULL OR char_length(btrim(justification)) BETWEEN 1 AND 500),
  total_usd numeric(14,2) DEFAULT 0 CHECK (total_usd >= 0) NOT NULL,
  split_flag boolean DEFAULT false NOT NULL,
  split_sibling_count integer DEFAULT 0 CHECK (split_sibling_count >= 0) NOT NULL,
  split_acknowledged_by uuid,
  insurance_override_reason text CHECK (insurance_override_reason IS NULL OR char_length(btrim(insurance_override_reason)) BETWEEN 1 AND 500),
  rejected_reason text CHECK (rejected_reason IS NULL OR char_length(btrim(rejected_reason)) BETWEEN 1 AND 300),
  cancelled_reason text CHECK (cancelled_reason IS NULL OR char_length(btrim(cancelled_reason)) BETWEEN 1 AND 300),
  cancelled_at timestamptz,
  cancelled_by uuid,
  copied_from_requisition_id uuid,
  submitted_at timestamptz,
  approved_at timestamptz,
  approved_by uuid,
  ordered_at timestamptz,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.requisition ADD CONSTRAINT pk_requisition PRIMARY KEY (org_id, id);
ALTER TABLE app.requisition ADD CONSTRAINT uq_requisition_number UNIQUE (org_id, number);
-- a direct purchase is for one work order (RQ11)
ALTER TABLE app.requisition ADD CONSTRAINT ck_requisition_direct CHECK (kind <> 'direct' OR work_order_id IS NOT NULL);
-- a reorder draft is a standard requisition; only a reorder draft is drafted by the system
ALTER TABLE app.requisition ADD CONSTRAINT ck_requisition_source CHECK (source <> 'reorder_draft' OR kind = 'standard');
ALTER TABLE app.requisition ADD CONSTRAINT ck_requisition_actor CHECK (drafted_by_actor_kind = 'human' OR source = 'reorder_draft');
ALTER TABLE app.requisition ADD CONSTRAINT ck_requisition_copy_self CHECK (copied_from_requisition_id IS NULL OR copied_from_requisition_id <> id);
-- the approval names who and when together; the approver is never the requester (409 requester_cannot_approve)
ALTER TABLE app.requisition ADD CONSTRAINT ck_requisition_approver CHECK (
  (approved_at IS NULL) = (approved_by IS NULL) AND (approved_by IS NULL OR approved_by <> requester_user_id));
ALTER TABLE app.requisition ADD CONSTRAINT ck_requisition_cancelled CHECK (
  (cancelled_at IS NULL) = (cancelled_by IS NULL)
  AND (state = 'cancelled') = (cancelled_at IS NOT NULL)
  AND (state <> 'cancelled' OR cancelled_reason IS NOT NULL)
  AND (cancelled_reason IS NULL OR state = 'cancelled'));
-- the facts each state needs
ALTER TABLE app.requisition ADD CONSTRAINT ck_requisition_state CHECK (
  (state NOT IN ('submitted','approved','rejected','changed') OR submitted_at IS NOT NULL)
  AND (state <> 'approved' OR approved_at IS NOT NULL)
  AND (state <> 'ordered' OR ordered_at IS NOT NULL)
  AND (state <> 'rejected' OR rejected_reason IS NOT NULL));
ALTER TABLE app.requisition ADD CONSTRAINT fk_requisition_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.requisition ADD CONSTRAINT fk_requisition_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.requisition ADD CONSTRAINT fk_requisition_vendor_id FOREIGN KEY (org_id, vendor_id) REFERENCES app.vendor (org_id, id);
ALTER TABLE app.requisition ADD CONSTRAINT fk_requisition_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.requisition ADD CONSTRAINT fk_requisition_split_acknowledged_by FOREIGN KEY (org_id, split_acknowledged_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.requisition ADD CONSTRAINT fk_requisition_cancelled_by FOREIGN KEY (org_id, cancelled_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.requisition ADD CONSTRAINT fk_requisition_approved_by FOREIGN KEY (org_id, approved_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.requisition ADD CONSTRAINT fk_requisition_copied_from_requisition_id FOREIGN KEY (org_id, copied_from_requisition_id) REFERENCES app.requisition (org_id, id);
-- one open reorder draft per site and preferred vendor (F-06; 23505 -> requisition_exists)
CREATE UNIQUE INDEX ux_requisition_reorder_draft ON app.requisition (org_id, site_id, vendor_id) NULLS NOT DISTINCT
  WHERE source = 'reorder_draft' AND state = 'draft';
-- the list (site and state filters, newest first), "mine", "awaiting my approval"
CREATE INDEX ix_requisition_site_id ON app.requisition (org_id, site_id, state, created_at DESC);
CREATE INDEX ix_requisition_requester_user_id ON app.requisition (org_id, requester_user_id, created_at DESC);
CREATE INDEX ix_requisition_awaiting ON app.requisition (org_id, site_id, submitted_at) WHERE state = 'submitted';
-- the split check: siblings at the site and vendor submitted in the window
CREATE INDEX ix_requisition_split ON app.requisition (org_id, site_id, vendor_id, submitted_at) WHERE submitted_at IS NOT NULL;
CREATE INDEX ix_requisition_vendor_id ON app.requisition (org_id, vendor_id) WHERE vendor_id IS NOT NULL;
CREATE INDEX ix_requisition_work_order_id ON app.requisition (org_id, work_order_id) WHERE work_order_id IS NOT NULL;
CREATE INDEX ix_requisition_split_acknowledged_by ON app.requisition (org_id, split_acknowledged_by) WHERE split_acknowledged_by IS NOT NULL;
CREATE INDEX ix_requisition_cancelled_by ON app.requisition (org_id, cancelled_by) WHERE cancelled_by IS NOT NULL;
CREATE INDEX ix_requisition_approved_by ON app.requisition (org_id, approved_by) WHERE approved_by IS NOT NULL;
CREATE INDEX ix_requisition_copied_from_requisition_id ON app.requisition (org_id, copied_from_requisition_id) WHERE copied_from_requisition_id IS NOT NULL;
ALTER TABLE app.requisition ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.requisition FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.requisition AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.requisition FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.requisition TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.requisition FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.requisition FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.requisition FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.requisition FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'number', 'kind', 'source', 'site_id', 'copied_from_requisition_id', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 2. requisition_line
CREATE TABLE app.requisition_line (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  requisition_id uuid NOT NULL,
  line_no integer CHECK (line_no >= 1) NOT NULL,
  part_id uuid,
  description text CHECK (char_length(btrim(description)) BETWEEN 1 AND 200) NOT NULL,
  quantity numeric(18,4) CHECK (quantity > 0) NOT NULL,
  purchase_unit_id uuid,
  conversion_factor numeric(18,6) DEFAULT 1 CHECK (conversion_factor > 0) NOT NULL,
  unit_text text CHECK (unit_text IS NULL OR char_length(btrim(unit_text)) BETWEEN 1 AND 20),
  estimated_unit_price_usd numeric(14,4) CHECK (estimated_unit_price_usd IS NULL OR estimated_unit_price_usd >= 0),
  line_total_usd numeric(14,2) CHECK (line_total_usd IS NULL OR line_total_usd >= 0),
  category_id uuid,
  storeroom_id uuid,
  needed_by date,
  suggested_by_reorder boolean DEFAULT false NOT NULL,
  reorder_evidence jsonb CHECK (reorder_evidence IS NULL OR jsonb_typeof(reorder_evidence) = 'object'),
  removed_at timestamptz,
  removed_by uuid,
  removed_by_approver boolean DEFAULT false NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.requisition_line ADD CONSTRAINT pk_requisition_line PRIMARY KEY (org_id, id);
-- a reorder suggestion names its part; only a suggestion carries the reorder evidence
ALTER TABLE app.requisition_line ADD CONSTRAINT ck_requisition_line_reorder CHECK (
  (NOT suggested_by_reorder OR part_id IS NOT NULL) AND (reorder_evidence IS NULL OR suggested_by_reorder));
ALTER TABLE app.requisition_line ADD CONSTRAINT ck_requisition_line_removed CHECK (
  (removed_at IS NULL) = (removed_by IS NULL) AND (NOT removed_by_approver OR removed_at IS NOT NULL));
ALTER TABLE app.requisition_line ADD CONSTRAINT fk_requisition_line_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.requisition_line ADD CONSTRAINT fk_requisition_line_requisition_id FOREIGN KEY (org_id, requisition_id) REFERENCES app.requisition (org_id, id);
ALTER TABLE app.requisition_line ADD CONSTRAINT fk_requisition_line_part_id FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id);
ALTER TABLE app.requisition_line ADD CONSTRAINT fk_requisition_line_purchase_unit_id FOREIGN KEY (org_id, purchase_unit_id) REFERENCES app.unit_of_measure (org_id, id);
ALTER TABLE app.requisition_line ADD CONSTRAINT fk_requisition_line_category_id FOREIGN KEY (org_id, category_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.requisition_line ADD CONSTRAINT fk_requisition_line_storeroom_id FOREIGN KEY (org_id, storeroom_id) REFERENCES app.stock_location (org_id, id);
ALTER TABLE app.requisition_line ADD CONSTRAINT fk_requisition_line_removed_by FOREIGN KEY (org_id, removed_by) REFERENCES app.app_user (org_id, id);
CREATE UNIQUE INDEX ux_requisition_line_no ON app.requisition_line (org_id, requisition_id, line_no) WHERE removed_at IS NULL;
-- one live suggested line per requisition, part and storeroom (the reorder draft upsert target)
CREATE UNIQUE INDEX ux_requisition_line_reorder ON app.requisition_line (org_id, requisition_id, part_id, storeroom_id) NULLS NOT DISTINCT
  WHERE suggested_by_reorder AND removed_at IS NULL;
CREATE INDEX ix_requisition_line_requisition_id ON app.requisition_line (org_id, requisition_id);
-- the open requisition quantity of a part at a storeroom (IOpenRequisitionLines)
CREATE INDEX ix_requisition_line_part_id ON app.requisition_line (org_id, part_id, storeroom_id) WHERE part_id IS NOT NULL AND removed_at IS NULL;
CREATE INDEX ix_requisition_line_part_id_all ON app.requisition_line (org_id, part_id) WHERE part_id IS NOT NULL;
CREATE INDEX ix_requisition_line_purchase_unit_id ON app.requisition_line (org_id, purchase_unit_id) WHERE purchase_unit_id IS NOT NULL;
CREATE INDEX ix_requisition_line_category_id ON app.requisition_line (org_id, category_id) WHERE category_id IS NOT NULL;
CREATE INDEX ix_requisition_line_storeroom_id ON app.requisition_line (org_id, storeroom_id) WHERE storeroom_id IS NOT NULL;
CREATE INDEX ix_requisition_line_removed_by ON app.requisition_line (org_id, removed_by) WHERE removed_by IS NOT NULL;
ALTER TABLE app.requisition_line ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.requisition_line FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.requisition_line AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.requisition_line FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.requisition_line TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.requisition_line FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.requisition_line FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.requisition_line FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.requisition_line FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'requisition_id', 'created_at', 'created_by');

-- a line without a catalogue part belongs to a direct requisition; a removed line is final (WW001). Fires first.
CREATE FUNCTION app.tg_requisition_line_rules() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
  r_kind text;
BEGIN
  IF TG_OP = 'UPDATE' AND OLD.removed_at IS NOT NULL AND (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
    RAISE EXCEPTION 'requisition line % is removed and cannot change', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_requisition_line_removed_final';
  END IF;
  IF NEW.part_id IS NULL AND (TG_OP = 'INSERT' OR OLD.part_id IS NOT NULL) THEN
    SELECT r.kind INTO r_kind FROM app.requisition r WHERE r.org_id = NEW.org_id AND r.id = NEW.requisition_id;
    -- a missing requisition is the key's error (23503)
    IF FOUND AND r_kind <> 'direct' THEN
      RAISE EXCEPTION 'requisition line %: a standard requisition orders catalogue parts', NEW.id
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_requisition_line_part';
    END IF;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_requisition_line_rules BEFORE INSERT OR UPDATE ON app.requisition_line
  FOR EACH ROW EXECUTE FUNCTION app.tg_requisition_line_rules();

-- ---------------------------------------------------------------- 3. requisition_decision (append-only)
CREATE TABLE app.requisition_decision (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  requisition_id uuid NOT NULL,
  round_no integer CHECK (round_no >= 1) NOT NULL,
  decision text CHECK (decision IN ('approve','reject','change')) NOT NULL,
  decided_by uuid NOT NULL,
  decided_at timestamptz DEFAULT now() NOT NULL,
  reason text CHECK (reason IS NULL OR char_length(btrim(reason)) BETWEEN 1 AND 500),
  amount_usd numeric(14,2) CHECK (amount_usd >= 0) NOT NULL,
  required_level text CHECK (required_level IN ('approve','administer')) NOT NULL,
  split_acknowledged boolean DEFAULT false NOT NULL,
  line_changes jsonb CHECK (line_changes IS NULL OR jsonb_typeof(line_changes) = 'array'),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL
);
ALTER TABLE app.requisition_decision ADD CONSTRAINT pk_requisition_decision PRIMARY KEY (org_id, id);
-- a rejection or a change gives its reason (422 reason_required)
ALTER TABLE app.requisition_decision ADD CONSTRAINT ck_requisition_decision_reason CHECK (decision = 'approve' OR reason IS NOT NULL);
-- a retried approve of the same round by the same person is one row
ALTER TABLE app.requisition_decision ADD CONSTRAINT uq_requisition_decision_round UNIQUE (org_id, requisition_id, round_no, decided_by, decision);
ALTER TABLE app.requisition_decision ADD CONSTRAINT fk_requisition_decision_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.requisition_decision ADD CONSTRAINT fk_requisition_decision_requisition_id FOREIGN KEY (org_id, requisition_id) REFERENCES app.requisition (org_id, id);
ALTER TABLE app.requisition_decision ADD CONSTRAINT fk_requisition_decision_decided_by FOREIGN KEY (org_id, decided_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_requisition_decision_decided_by ON app.requisition_decision (org_id, decided_by);
ALTER TABLE app.requisition_decision ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.requisition_decision FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.requisition_decision AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.requisition_decision FROM PUBLIC;
GRANT SELECT, INSERT ON app.requisition_decision TO ww_app;
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.requisition_decision FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.requisition_decision FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.requisition_decision FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- ---------------------------------------------------------------- 4. purchase_order (D17)
CREATE TABLE app.purchase_order (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  number text CHECK (char_length(number) BETWEEN 1 AND 30) NOT NULL,
  state text DEFAULT 'draft' CHECK (state IN ('draft','approved','sent','partially_received','received','closed','cancelled')) NOT NULL,
  vendor_id uuid NOT NULL,
  requisition_id uuid NOT NULL,
  ship_to_storeroom_id uuid NOT NULL,
  site_id uuid NOT NULL,
  revision_no integer DEFAULT 0 CHECK (revision_no >= 0) NOT NULL,
  approved_total_usd numeric(14,2) CHECK (approved_total_usd IS NULL OR approved_total_usd >= 0),
  total_usd numeric(14,2) DEFAULT 0 CHECK (total_usd >= 0) NOT NULL,
  expected_date date,
  payment_terms_snapshot text CHECK (payment_terms_snapshot IS NULL OR char_length(btrim(payment_terms_snapshot)) BETWEEN 1 AND 120),
  notes text CHECK (notes IS NULL OR char_length(btrim(notes)) BETWEEN 1 AND 1000),
  insurance_override_reason text CHECK (insurance_override_reason IS NULL OR char_length(btrim(insurance_override_reason)) BETWEEN 1 AND 500),
  approved_by uuid,
  approved_at timestamptz,
  sent_at timestamptz,
  sent_by uuid,
  sent_method text CHECK (sent_method IS NULL OR sent_method IN ('printed','handed_over','emailed_outside')),
  cancel_reason text CHECK (cancel_reason IS NULL OR char_length(btrim(cancel_reason)) BETWEEN 1 AND 300),
  close_note text CHECK (close_note IS NULL OR char_length(btrim(close_note)) BETWEEN 1 AND 300),
  closed_at timestamptz,
  closed_by uuid,
  cancelled_at timestamptz,
  cancelled_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.purchase_order ADD CONSTRAINT pk_purchase_order PRIMARY KEY (org_id, id);
ALTER TABLE app.purchase_order ADD CONSTRAINT uq_purchase_order_number UNIQUE (org_id, number);
ALTER TABLE app.purchase_order ADD CONSTRAINT ck_purchase_order_approved CHECK ((approved_at IS NULL) = (approved_by IS NULL));
ALTER TABLE app.purchase_order ADD CONSTRAINT ck_purchase_order_sent CHECK (
  (sent_at IS NULL) = (sent_by IS NULL) AND (sent_at IS NULL) = (sent_method IS NULL));
ALTER TABLE app.purchase_order ADD CONSTRAINT ck_purchase_order_closed CHECK (
  (closed_at IS NULL) = (closed_by IS NULL) AND (state = 'closed') = (closed_at IS NOT NULL) AND (close_note IS NULL OR closed_at IS NOT NULL));
ALTER TABLE app.purchase_order ADD CONSTRAINT ck_purchase_order_cancelled CHECK (
  (cancelled_at IS NULL) = (cancelled_by IS NULL) AND (state = 'cancelled') = (cancelled_at IS NOT NULL)
  AND (state = 'cancelled') = (cancel_reason IS NOT NULL));
-- the facts each state needs: a draft is neither approved nor sent; approved onwards is approved; sent onwards is sent
ALTER TABLE app.purchase_order ADD CONSTRAINT ck_purchase_order_state CHECK (
  (state <> 'draft' OR (approved_at IS NULL AND sent_at IS NULL))
  AND (state NOT IN ('approved','sent','partially_received','received') OR approved_at IS NOT NULL)
  AND (state NOT IN ('sent','partially_received','received') OR sent_at IS NOT NULL));
ALTER TABLE app.purchase_order ADD CONSTRAINT fk_purchase_order_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.purchase_order ADD CONSTRAINT fk_purchase_order_vendor_id FOREIGN KEY (org_id, vendor_id) REFERENCES app.vendor (org_id, id);
ALTER TABLE app.purchase_order ADD CONSTRAINT fk_purchase_order_requisition_id FOREIGN KEY (org_id, requisition_id) REFERENCES app.requisition (org_id, id);
ALTER TABLE app.purchase_order ADD CONSTRAINT fk_purchase_order_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.purchase_order ADD CONSTRAINT fk_purchase_order_ship_to_storeroom_id FOREIGN KEY (org_id, ship_to_storeroom_id) REFERENCES app.stock_location (org_id, id);
-- the ship-to storeroom belongs to the order's site
ALTER TABLE app.purchase_order ADD CONSTRAINT fk_purchase_order_ship_to_site FOREIGN KEY (org_id, site_id, ship_to_storeroom_id) REFERENCES app.stock_location (org_id, site_id, id);
ALTER TABLE app.purchase_order ADD CONSTRAINT fk_purchase_order_approved_by FOREIGN KEY (org_id, approved_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.purchase_order ADD CONSTRAINT fk_purchase_order_sent_by FOREIGN KEY (org_id, sent_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.purchase_order ADD CONSTRAINT fk_purchase_order_closed_by FOREIGN KEY (org_id, closed_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.purchase_order ADD CONSTRAINT fk_purchase_order_cancelled_by FOREIGN KEY (org_id, cancelled_by) REFERENCES app.app_user (org_id, id);
-- one live order per requisition, vendor and ship-to storeroom (the idempotent create)
CREATE UNIQUE INDEX ux_purchase_order_requisition_group ON app.purchase_order (org_id, requisition_id, vendor_id, ship_to_storeroom_id)
  WHERE state <> 'cancelled';
CREATE INDEX ix_purchase_order_requisition_id ON app.purchase_order (org_id, requisition_id);
-- the list (site and state filters, newest first) and the vendor's orders
CREATE INDEX ix_purchase_order_site_id ON app.purchase_order (org_id, site_id, state, created_at DESC);
CREATE INDEX ix_purchase_order_vendor_id ON app.purchase_order (org_id, vendor_id, state);
-- on order into a storeroom (IOnOrderSource)
CREATE INDEX ix_purchase_order_ship_to_storeroom_id ON app.purchase_order (org_id, ship_to_storeroom_id, state);
CREATE INDEX ix_purchase_order_ship_to_site ON app.purchase_order (org_id, site_id, ship_to_storeroom_id);
CREATE INDEX ix_purchase_order_approved_by ON app.purchase_order (org_id, approved_by) WHERE approved_by IS NOT NULL;
CREATE INDEX ix_purchase_order_sent_by ON app.purchase_order (org_id, sent_by) WHERE sent_by IS NOT NULL;
CREATE INDEX ix_purchase_order_closed_by ON app.purchase_order (org_id, closed_by) WHERE closed_by IS NOT NULL;
CREATE INDEX ix_purchase_order_cancelled_by ON app.purchase_order (org_id, cancelled_by) WHERE cancelled_by IS NOT NULL;
ALTER TABLE app.purchase_order ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.purchase_order FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.purchase_order AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.purchase_order FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.purchase_order TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.purchase_order FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.purchase_order FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.purchase_order FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.purchase_order FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'number', 'vendor_id', 'requisition_id', 'ship_to_storeroom_id', 'site_id', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 5. purchase_order_line
CREATE TABLE app.purchase_order_line (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  purchase_order_id uuid NOT NULL,
  line_no integer CHECK (line_no >= 1) NOT NULL,
  requisition_line_id uuid NOT NULL,
  part_id uuid,
  description text CHECK (char_length(btrim(description)) BETWEEN 1 AND 200) NOT NULL,
  quantity_ordered numeric(18,4) CHECK (quantity_ordered > 0) NOT NULL,
  purchase_unit_id uuid,
  conversion_factor numeric(18,6) DEFAULT 1 CHECK (conversion_factor > 0) NOT NULL,
  unit_price_usd numeric(14,4) CHECK (unit_price_usd >= 0) NOT NULL,
  amount_usd numeric(14,2) CHECK (amount_usd >= 0) NOT NULL,
  expected_date date,
  work_order_id uuid,
  storeroom_id uuid,
  received_qty numeric(18,4) DEFAULT 0 CHECK (received_qty >= 0) NOT NULL,
  short_closed_qty numeric(18,4) DEFAULT 0 CHECK (short_closed_qty >= 0) NOT NULL,
  short_close_reason text CHECK (short_close_reason IS NULL OR char_length(btrim(short_close_reason)) BETWEEN 1 AND 300),
  cancelled boolean DEFAULT false NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.purchase_order_line ADD CONSTRAINT pk_purchase_order_line PRIMARY KEY (org_id, id);
ALTER TABLE app.purchase_order_line ADD CONSTRAINT uq_purchase_order_line_no UNIQUE (org_id, purchase_order_id, line_no);
-- a short-closed quantity gives its reason, and a reason belongs to a short-close (422 reason_required)
ALTER TABLE app.purchase_order_line ADD CONSTRAINT ck_purchase_order_line_short_close CHECK ((short_closed_qty > 0) = (short_close_reason IS NOT NULL));
ALTER TABLE app.purchase_order_line ADD CONSTRAINT fk_purchase_order_line_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.purchase_order_line ADD CONSTRAINT fk_purchase_order_line_purchase_order_id FOREIGN KEY (org_id, purchase_order_id) REFERENCES app.purchase_order (org_id, id);
ALTER TABLE app.purchase_order_line ADD CONSTRAINT fk_purchase_order_line_requisition_line_id FOREIGN KEY (org_id, requisition_line_id) REFERENCES app.requisition_line (org_id, id);
ALTER TABLE app.purchase_order_line ADD CONSTRAINT fk_purchase_order_line_part_id FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id);
ALTER TABLE app.purchase_order_line ADD CONSTRAINT fk_purchase_order_line_purchase_unit_id FOREIGN KEY (org_id, purchase_unit_id) REFERENCES app.unit_of_measure (org_id, id);
ALTER TABLE app.purchase_order_line ADD CONSTRAINT fk_purchase_order_line_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.purchase_order_line ADD CONSTRAINT fk_purchase_order_line_storeroom_id FOREIGN KEY (org_id, storeroom_id) REFERENCES app.stock_location (org_id, id);
CREATE INDEX ix_purchase_order_line_purchase_order_id ON app.purchase_order_line (org_id, purchase_order_id);
CREATE INDEX ix_purchase_order_line_requisition_line_id ON app.purchase_order_line (org_id, requisition_line_id);
-- on order of a part (IOnOrderSource)
CREATE INDEX ix_purchase_order_line_part_id ON app.purchase_order_line (org_id, part_id) WHERE part_id IS NOT NULL;
CREATE INDEX ix_purchase_order_line_purchase_unit_id ON app.purchase_order_line (org_id, purchase_unit_id) WHERE purchase_unit_id IS NOT NULL;
CREATE INDEX ix_purchase_order_line_work_order_id ON app.purchase_order_line (org_id, work_order_id) WHERE work_order_id IS NOT NULL;
CREATE INDEX ix_purchase_order_line_storeroom_id ON app.purchase_order_line (org_id, storeroom_id) WHERE storeroom_id IS NOT NULL;
ALTER TABLE app.purchase_order_line ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.purchase_order_line FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.purchase_order_line AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.purchase_order_line FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.purchase_order_line TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.purchase_order_line FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.purchase_order_line FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.purchase_order_line FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.purchase_order_line FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'purchase_order_id', 'line_no', 'requisition_line_id', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 6. purchase_order_revision (append-only)
CREATE TABLE app.purchase_order_revision (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  purchase_order_id uuid NOT NULL,
  revision_no integer CHECK (revision_no >= 1) NOT NULL,
  reason text CHECK (char_length(btrim(reason)) BETWEEN 3 AND 500) NOT NULL,
  changed_by uuid NOT NULL,
  changed_at timestamptz DEFAULT now() NOT NULL,
  before jsonb CHECK (jsonb_typeof(before) = 'object') NOT NULL,
  after jsonb CHECK (jsonb_typeof(after) = 'object') NOT NULL,
  total_before_usd numeric(14,2) CHECK (total_before_usd >= 0) NOT NULL,
  total_after_usd numeric(14,2) CHECK (total_after_usd >= 0) NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL
);
ALTER TABLE app.purchase_order_revision ADD CONSTRAINT pk_purchase_order_revision PRIMARY KEY (org_id, id);
ALTER TABLE app.purchase_order_revision ADD CONSTRAINT uq_purchase_order_revision_no UNIQUE (org_id, purchase_order_id, revision_no);
ALTER TABLE app.purchase_order_revision ADD CONSTRAINT fk_purchase_order_revision_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.purchase_order_revision ADD CONSTRAINT fk_purchase_order_revision_purchase_order_id FOREIGN KEY (org_id, purchase_order_id) REFERENCES app.purchase_order (org_id, id);
ALTER TABLE app.purchase_order_revision ADD CONSTRAINT fk_purchase_order_revision_changed_by FOREIGN KEY (org_id, changed_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_purchase_order_revision_changed_by ON app.purchase_order_revision (org_id, changed_by);
ALTER TABLE app.purchase_order_revision ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.purchase_order_revision FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.purchase_order_revision AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.purchase_order_revision FROM PUBLIC;
GRANT SELECT, INSERT ON app.purchase_order_revision TO ww_app;
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.purchase_order_revision FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.purchase_order_revision FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.purchase_order_revision FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- ---------------------------------------------------------------- 7. purchase_order_send_record (append-only)
CREATE TABLE app.purchase_order_send_record (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  purchase_order_id uuid NOT NULL,
  revision_no integer CHECK (revision_no >= 0) NOT NULL,
  method text CHECK (method IN ('printed','handed_over','emailed_outside')) NOT NULL,
  reference text CHECK (reference IS NULL OR char_length(btrim(reference)) BETWEEN 1 AND 200),
  sent_by uuid NOT NULL,
  sent_at timestamptz DEFAULT now() NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL
);
ALTER TABLE app.purchase_order_send_record ADD CONSTRAINT pk_purchase_order_send_record PRIMARY KEY (org_id, id);
-- the reference is never an email address (422 reference_not_email; no vendor address is stored)
ALTER TABLE app.purchase_order_send_record ADD CONSTRAINT ck_purchase_order_send_record_reference CHECK (reference IS NULL OR reference !~ '@');
ALTER TABLE app.purchase_order_send_record ADD CONSTRAINT fk_purchase_order_send_record_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.purchase_order_send_record ADD CONSTRAINT fk_purchase_order_send_record_purchase_order_id FOREIGN KEY (org_id, purchase_order_id) REFERENCES app.purchase_order (org_id, id);
ALTER TABLE app.purchase_order_send_record ADD CONSTRAINT fk_purchase_order_send_record_sent_by FOREIGN KEY (org_id, sent_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_purchase_order_send_record_purchase_order_id ON app.purchase_order_send_record (org_id, purchase_order_id, sent_at);
CREATE INDEX ix_purchase_order_send_record_sent_by ON app.purchase_order_send_record (org_id, sent_by);
ALTER TABLE app.purchase_order_send_record ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.purchase_order_send_record FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.purchase_order_send_record AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.purchase_order_send_record FROM PUBLIC;
GRANT SELECT, INSERT ON app.purchase_order_send_record TO ww_app;
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.purchase_order_send_record FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.purchase_order_send_record FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.purchase_order_send_record FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- ---------------------------------------------------------------- 8. po_receipt (append-only header)
CREATE TABLE app.po_receipt (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  number text CHECK (char_length(number) BETWEEN 1 AND 30) NOT NULL,
  kind text CHECK (kind IN ('standard','direct')) NOT NULL,
  purchase_order_id uuid,
  requisition_id uuid,
  site_id uuid NOT NULL,
  received_by uuid NOT NULL,
  received_at timestamptz DEFAULT now() NOT NULL,
  packing_slip_ref text CHECK (packing_slip_ref IS NULL OR char_length(btrim(packing_slip_ref)) BETWEEN 1 AND 60),
  note text CHECK (note IS NULL OR char_length(btrim(note)) BETWEEN 1 AND 500),
  idempotency_key text CHECK (char_length(idempotency_key) BETWEEN 1 AND 220) NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL
);
ALTER TABLE app.po_receipt ADD CONSTRAINT pk_po_receipt PRIMARY KEY (org_id, id);
ALTER TABLE app.po_receipt ADD CONSTRAINT uq_po_receipt_number UNIQUE (org_id, number);
-- a retried receipt (same X-Client-Operation-Id) is one receipt
ALTER TABLE app.po_receipt ADD CONSTRAINT uq_po_receipt_idempotency_key UNIQUE (org_id, idempotency_key);
-- a standard receipt is against a purchase order; a direct receipt is against its requisition, with no order
ALTER TABLE app.po_receipt ADD CONSTRAINT ck_po_receipt_kind CHECK (
  (kind = 'standard' AND purchase_order_id IS NOT NULL)
  OR (kind = 'direct' AND purchase_order_id IS NULL AND requisition_id IS NOT NULL));
ALTER TABLE app.po_receipt ADD CONSTRAINT fk_po_receipt_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.po_receipt ADD CONSTRAINT fk_po_receipt_purchase_order_id FOREIGN KEY (org_id, purchase_order_id) REFERENCES app.purchase_order (org_id, id);
ALTER TABLE app.po_receipt ADD CONSTRAINT fk_po_receipt_requisition_id FOREIGN KEY (org_id, requisition_id) REFERENCES app.requisition (org_id, id);
ALTER TABLE app.po_receipt ADD CONSTRAINT fk_po_receipt_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.po_receipt ADD CONSTRAINT fk_po_receipt_received_by FOREIGN KEY (org_id, received_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_po_receipt_purchase_order_id ON app.po_receipt (org_id, purchase_order_id, received_at) WHERE purchase_order_id IS NOT NULL;
CREATE INDEX ix_po_receipt_requisition_id ON app.po_receipt (org_id, requisition_id) WHERE requisition_id IS NOT NULL;
-- the receipts list (site filter, newest first)
CREATE INDEX ix_po_receipt_site_id ON app.po_receipt (org_id, site_id, received_at DESC);
CREATE INDEX ix_po_receipt_received_by ON app.po_receipt (org_id, received_by);
ALTER TABLE app.po_receipt ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.po_receipt FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.po_receipt AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.po_receipt FROM PUBLIC;
GRANT SELECT, INSERT ON app.po_receipt TO ww_app;
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.po_receipt FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.po_receipt FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.po_receipt FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- ---------------------------------------------------------------- 9. po_receipt_line
CREATE TABLE app.po_receipt_line (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  po_receipt_id uuid NOT NULL,
  line_no integer CHECK (line_no >= 1) NOT NULL,
  purchase_order_line_id uuid,
  part_id uuid,
  kind text CHECK (kind IN ('receive','return')) NOT NULL,
  quantity numeric(18,4) CHECK (quantity > 0) NOT NULL,
  conversion_factor numeric(18,6) DEFAULT 1 CHECK (conversion_factor > 0) NOT NULL,
  base_quantity numeric(18,4) CHECK (base_quantity > 0) NOT NULL,
  received_unit_price_usd numeric(14,4) CHECK (received_unit_price_usd IS NULL OR received_unit_price_usd >= 0),
  ordered_unit_price_usd numeric(14,4) CHECK (ordered_unit_price_usd IS NULL OR ordered_unit_price_usd >= 0),
  price_variance_pct numeric(9,4),
  over_receipt boolean DEFAULT false NOT NULL,
  state text CHECK (state IN ('held','accepted','returned')) NOT NULL,
  hold_reason text CHECK (hold_reason IS NULL OR hold_reason IN ('over_receipt','price_variance','work_order_closed')),
  bin_id uuid,
  ledger_transaction_id uuid,
  work_order_part_line_id uuid,
  returns_receipt_line_id uuid,
  decided_by uuid,
  decided_at timestamptz,
  decision_reason text CHECK (decision_reason IS NULL OR char_length(btrim(decision_reason)) BETWEEN 1 AND 500),
  return_reason text CHECK (return_reason IS NULL OR char_length(btrim(return_reason)) BETWEEN 1 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.po_receipt_line ADD CONSTRAINT pk_po_receipt_line PRIMARY KEY (org_id, id);
ALTER TABLE app.po_receipt_line ADD CONSTRAINT uq_po_receipt_line_no UNIQUE (org_id, po_receipt_id, line_no);
-- a return to vendor names the line it returns, is returned and gives its reason; only a return names a returned line
ALTER TABLE app.po_receipt_line ADD CONSTRAINT ck_po_receipt_line_return CHECK (
  (kind = 'return') = (returns_receipt_line_id IS NOT NULL)
  AND (kind <> 'return' OR (state = 'returned' AND return_reason IS NOT NULL))
  AND (return_reason IS NULL OR kind = 'return')
  AND (returns_receipt_line_id IS NULL OR returns_receipt_line_id <> id));
-- a held line names why and has posted nothing; only a receive line is held; the excess of an over-receipt is held as such
ALTER TABLE app.po_receipt_line ADD CONSTRAINT ck_po_receipt_line_hold CHECK (
  (state <> 'held' OR (hold_reason IS NOT NULL AND ledger_transaction_id IS NULL))
  AND (hold_reason IS NULL OR kind = 'receive')
  AND (NOT over_receipt OR hold_reason = 'over_receipt'));
-- the decision names who and when together, only on a decided held line (the hold reason stays as history)
ALTER TABLE app.po_receipt_line ADD CONSTRAINT ck_po_receipt_line_decided CHECK (
  (decided_by IS NULL) = (decided_at IS NULL)
  AND (decided_at IS NULL OR (hold_reason IS NOT NULL AND state <> 'held'))
  AND (decision_reason IS NULL OR decided_at IS NOT NULL));
-- the person who decides a held line is never the person who received it (409 receiver_conflict)
ALTER TABLE app.po_receipt_line ADD CONSTRAINT ck_po_receipt_line_decider CHECK (decided_by IS NULL OR decided_by <> created_by);
ALTER TABLE app.po_receipt_line ADD CONSTRAINT fk_po_receipt_line_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.po_receipt_line ADD CONSTRAINT fk_po_receipt_line_po_receipt_id FOREIGN KEY (org_id, po_receipt_id) REFERENCES app.po_receipt (org_id, id);
ALTER TABLE app.po_receipt_line ADD CONSTRAINT fk_po_receipt_line_purchase_order_line_id FOREIGN KEY (org_id, purchase_order_line_id) REFERENCES app.purchase_order_line (org_id, id);
ALTER TABLE app.po_receipt_line ADD CONSTRAINT fk_po_receipt_line_part_id FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id);
ALTER TABLE app.po_receipt_line ADD CONSTRAINT fk_po_receipt_line_bin_id FOREIGN KEY (org_id, bin_id) REFERENCES app.stock_location (org_id, id);
ALTER TABLE app.po_receipt_line ADD CONSTRAINT fk_po_receipt_line_ledger_transaction_id FOREIGN KEY (org_id, ledger_transaction_id) REFERENCES app.stock_transaction (org_id, id);
ALTER TABLE app.po_receipt_line ADD CONSTRAINT fk_po_receipt_line_work_order_part_line_id FOREIGN KEY (org_id, work_order_part_line_id) REFERENCES app.work_order_part_line (org_id, id);
ALTER TABLE app.po_receipt_line ADD CONSTRAINT fk_po_receipt_line_returns_receipt_line_id FOREIGN KEY (org_id, returns_receipt_line_id) REFERENCES app.po_receipt_line (org_id, id);
ALTER TABLE app.po_receipt_line ADD CONSTRAINT fk_po_receipt_line_decided_by FOREIGN KEY (org_id, decided_by) REFERENCES app.app_user (org_id, id);
-- one receipt line per ledger row
CREATE UNIQUE INDEX ux_po_receipt_line_ledger ON app.po_receipt_line (org_id, ledger_transaction_id) WHERE ledger_transaction_id IS NOT NULL;
CREATE INDEX ix_po_receipt_line_po_receipt_id ON app.po_receipt_line (org_id, po_receipt_id);
CREATE INDEX ix_po_receipt_line_purchase_order_line_id ON app.po_receipt_line (org_id, purchase_order_line_id) WHERE purchase_order_line_id IS NOT NULL;
CREATE INDEX ix_po_receipt_line_part_id ON app.po_receipt_line (org_id, part_id) WHERE part_id IS NOT NULL;
CREATE INDEX ix_po_receipt_line_bin_id ON app.po_receipt_line (org_id, bin_id) WHERE bin_id IS NOT NULL;
CREATE INDEX ix_po_receipt_line_work_order_part_line_id ON app.po_receipt_line (org_id, work_order_part_line_id) WHERE work_order_part_line_id IS NOT NULL;
CREATE INDEX ix_po_receipt_line_returns_receipt_line_id ON app.po_receipt_line (org_id, returns_receipt_line_id) WHERE returns_receipt_line_id IS NOT NULL;
CREATE INDEX ix_po_receipt_line_decided_by ON app.po_receipt_line (org_id, decided_by) WHERE decided_by IS NOT NULL;
-- the held queue
CREATE INDEX ix_po_receipt_line_held ON app.po_receipt_line (org_id, created_at) WHERE state = 'held';
ALTER TABLE app.po_receipt_line ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.po_receipt_line FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.po_receipt_line AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.po_receipt_line FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.po_receipt_line TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.po_receipt_line FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.po_receipt_line FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.po_receipt_line FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.po_receipt_line FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'po_receipt_id', 'line_no', 'purchase_order_line_id', 'part_id', 'kind', 'quantity', 'conversion_factor', 'base_quantity',
  'received_unit_price_usd', 'ordered_unit_price_usd', 'price_variance_pct', 'over_receipt', 'returns_receipt_line_id',
  'created_at', 'created_by');

-- RL1-RL5 at the database floor (WW001, labelled): a receive line is inserted held or accepted; an accepted or returned
-- line is frozen, except that its ledger_transaction_id may be set once from null (the ledger row and the line written in
-- one transaction in either order); only a held line is decided. Fires first (name order).
CREATE FUNCTION app.tg_po_receipt_line_rules() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by','ledger_transaction_id'];
BEGIN
  IF TG_OP = 'INSERT' THEN
    IF NEW.kind = 'receive' AND NEW.state NOT IN ('held','accepted') THEN
      RAISE EXCEPTION 'receipt line %: a received line is saved held or accepted', NEW.id
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_po_receipt_line_transition';
    END IF;
    RETURN NEW;
  END IF;
  IF OLD.state IN ('accepted','returned') AND (
       (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols)
       OR (OLD.ledger_transaction_id IS NOT NULL AND NEW.ledger_transaction_id IS DISTINCT FROM OLD.ledger_transaction_id)) THEN
    RAISE EXCEPTION 'receipt line % is % and cannot change (a return to vendor is a new line)', OLD.id, OLD.state
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_po_receipt_line_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_po_receipt_line_rules BEFORE INSERT OR UPDATE ON app.po_receipt_line
  FOR EACH ROW EXECUTE FUNCTION app.tg_po_receipt_line_rules();

-- ---------------------------------------------------------------- 10. part_price.receipt_line_id key (M062 column)
ALTER TABLE app.part_price ADD CONSTRAINT fk_part_price_receipt_line_id FOREIGN KEY (org_id, receipt_line_id) REFERENCES app.po_receipt_line (org_id, id) NOT VALID;
ALTER TABLE app.part_price VALIDATE CONSTRAINT fk_part_price_receipt_line_id;

-- ---------------------------------------------------------------- 11. reorder_heartbeat
CREATE TABLE app.reorder_heartbeat (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  last_run_at timestamptz DEFAULT now() NOT NULL,
  last_result text CHECK (last_result IN ('ok','failed','skipped')) NOT NULL,
  failure_code text CHECK (failure_code IS NULL OR char_length(btrim(failure_code)) BETWEEN 1 AND 40),
  drafts_created integer DEFAULT 0 CHECK (drafts_created >= 0) NOT NULL,
  worker_instance text CHECK (worker_instance IS NULL OR char_length(btrim(worker_instance)) BETWEEN 1 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.reorder_heartbeat ADD CONSTRAINT pk_reorder_heartbeat PRIMARY KEY (org_id, id);
-- one row per organization: the job's INSERT ... ON CONFLICT ON CONSTRAINT uq_reorder_heartbeat_org DO UPDATE target
ALTER TABLE app.reorder_heartbeat ADD CONSTRAINT uq_reorder_heartbeat_org UNIQUE (org_id);
-- a failed run names its failure code
ALTER TABLE app.reorder_heartbeat ADD CONSTRAINT ck_reorder_heartbeat_failed CHECK ((last_result = 'failed') = (failure_code IS NOT NULL));
ALTER TABLE app.reorder_heartbeat ADD CONSTRAINT fk_reorder_heartbeat_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.reorder_heartbeat ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.reorder_heartbeat FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.reorder_heartbeat AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.reorder_heartbeat FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.reorder_heartbeat TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.reorder_heartbeat FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.reorder_heartbeat FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.reorder_heartbeat FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.reorder_heartbeat FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('created_at', 'created_by');
