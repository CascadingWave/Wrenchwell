-- M214 (Run 13 round R2, Pack B Fleet DVIR; Functional Spec Fleet R2 section 2; Addendum FL12; rulings F1220, F1223). Additive only:
-- M001-M130 and M200-M213 are not edited. No new table, no data change.
-- platform.notification_type (M002, no org_id) gains the two keys a pack notification_types item carries since Run 12 (audience_role,
-- template_key) and the manifest handler did not store (NotificationTypesPackHandler, Run 12 R1b: "the audience role and the template key
-- stay in the content version"). R2 delivers pack notices to the holders of the audience role at the site (F1220, the role-holder resolver
-- F1223), so the type row carries both:
-- 1. audience_role text NULL: a role template code (for example fleet_manager, shop_lead) or a baseline role name (for example Supervisor,
--    Safety Coordinator), 1 to 60 characters trimmed (the manifest validation bound, PackManifestValidation audience_role 60).
-- 2. template_key text NULL: the template code of the notice, ^[a-z][a-z0-9_]{0,59}$ (the manifest validation Code shape).
-- Both null for a core notification type and for every existing row until the loader writes them. The table keeps its M002 grants
-- (SELECT for ww_app and ww_operator; the owner-role loader writes it).
-- Locks: ADD COLUMN nullable, no default (catalog only, no rewrite); each CHECK is added NOT VALID and validated after (a scan without
-- rewrite under SHARE UPDATE EXCLUSIVE, a small platform table).

ALTER TABLE platform.notification_type ADD COLUMN audience_role text;
ALTER TABLE platform.notification_type ADD CONSTRAINT ck_notification_type_audience_role CHECK (
  audience_role IS NULL OR char_length(btrim(audience_role)) BETWEEN 1 AND 60) NOT VALID;
ALTER TABLE platform.notification_type VALIDATE CONSTRAINT ck_notification_type_audience_role;
ALTER TABLE platform.notification_type ADD COLUMN template_key text;
ALTER TABLE platform.notification_type ADD CONSTRAINT ck_notification_type_template_key CHECK (
  template_key IS NULL OR (char_length(template_key) BETWEEN 1 AND 60 AND template_key ~ '^[a-z][a-z0-9_]{0,59}$')) NOT VALID;
ALTER TABLE platform.notification_type VALIDATE CONSTRAINT ck_notification_type_template_key;
