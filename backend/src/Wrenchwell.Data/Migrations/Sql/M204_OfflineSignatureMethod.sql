-- M204 (Run 8 round R3a, WOM-51-R8; Addendum 4.5 as ruled R8-33/R8-34; MOB-18). Additive only: the M031 pattern of
-- widening a CHECK vocabulary. app.signature.auth_method gains 'device_pin_offline' - the method an auditor reads
-- on a signature that was verified by the signer's own device PIN while offline and ACCEPTED by the server only for
-- a mobile-bearer session of the same user on a registered, unrevoked device at the SIMPLE level. The coupling
-- constraint makes that level rule a database fact: a part11-level row can never carry the offline method.
-- Locks: two constraint swaps on app.signature, no scan of row data beyond the CHECK validation.
ALTER TABLE app.signature DROP CONSTRAINT signature_auth_method_check;
ALTER TABLE app.signature ADD CONSTRAINT signature_auth_method_check
  CHECK (auth_method IN ('session', 'credential', 'pin', 'credential_and_second_factor', 'device_pin_offline'));
ALTER TABLE app.signature ADD CONSTRAINT ck_signature_offline_method
  CHECK (auth_method <> 'device_pin_offline' OR level = 'simple');
