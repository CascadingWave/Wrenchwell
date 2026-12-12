-- M267 (Run 15 round R2, credential reset by two people; Functional Spec Pack D R2 section 4.2 and R3 section 4.1 "non-signer targets apply at
-- once by one administrator (still a recorded request)", Addendum PD12; backend builder finding on M266, disclosed). Additive in effect: no
-- table, column or row changes; one CHECK of app.credential_reset_request (M266, created in this run, empty on every deployment) is replaced by
-- a wider one. M266's ck_credential_reset_request_second_admin let only a flagged single-administrator row name the requester as decider, so a
-- request about a person holding no signing permission (applied at once by the requesting administrator, single_administrator false, PD12)
-- could not be stored as applied (the state CHECK needs a decider on an applied row). The new CHECK keeps the two-person floor for every
-- signer target (target_is_signer is immutable after insert: tg_a_credential_reset_request_frozen does not list it) and lets the requester
-- decide a non-signer's request. ck_credential_reset_request_target_not_decider and ck_credential_reset_request_single_admin are unchanged.
-- Locks: ACCESS EXCLUSIVE on app.credential_reset_request for an instant (the new CHECK validates the existing rows; none exist before R2 ships).
ALTER TABLE app.credential_reset_request DROP CONSTRAINT ck_credential_reset_request_second_admin;
ALTER TABLE app.credential_reset_request ADD CONSTRAINT ck_credential_reset_request_second_admin CHECK (decided_by IS NULL OR single_administrator OR NOT target_is_signer OR decided_by <> requested_by);
