-- M024 (round R6, identity gaps): what the PDM lacks for PLT-18 AC4 ("uses a team for a permission scope"). Additive only.
-- app.team_role_assignment: a dated, site-scoped role grant to a team, the team counterpart of app.role_assignment.
-- Members hold the role only while their membership is live (app.team_member.left_on IS NULL) and the grant is
-- effective; removing a member or revoking the grant takes effect on the member's next request. Never deleted: a grant
-- ends by effective_to with revoked_by and a reason, exactly like a person's role assignment.
CREATE TABLE app.team_role_assignment (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  team_id uuid NOT NULL,
  role_id uuid NOT NULL,
  site_scope_id uuid NOT NULL,
  effective_from timestamptz DEFAULT now() NOT NULL,
  effective_to timestamptz,
  granted_by uuid NOT NULL,
  grant_reason text CHECK (char_length(grant_reason) BETWEEN 1 AND 500) NOT NULL,
  revoked_by uuid,
  revoke_reason text CHECK (revoke_reason IS NULL OR char_length(revoke_reason) BETWEEN 1 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.team_role_assignment ADD CONSTRAINT pk_team_role_assignment PRIMARY KEY (org_id, id);
ALTER TABLE app.team_role_assignment ADD CONSTRAINT ck_team_role_assignment_range CHECK (effective_to IS NULL OR effective_to > effective_from);
ALTER TABLE app.team_role_assignment ADD CONSTRAINT ck_team_role_assignment_revoke_complete CHECK ((revoked_by IS NULL) = (revoke_reason IS NULL));
ALTER TABLE app.team_role_assignment ADD CONSTRAINT fk_team_role_assignment_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.team_role_assignment ADD CONSTRAINT fk_team_role_assignment_team_id FOREIGN KEY (org_id, team_id) REFERENCES app.team (org_id, id);
ALTER TABLE app.team_role_assignment ADD CONSTRAINT fk_team_role_assignment_role_id FOREIGN KEY (org_id, role_id) REFERENCES app.role (org_id, id);
ALTER TABLE app.team_role_assignment ADD CONSTRAINT fk_team_role_assignment_site_scope_id FOREIGN KEY (org_id, site_scope_id) REFERENCES app.site_scope (org_id, id);
ALTER TABLE app.team_role_assignment ADD CONSTRAINT fk_team_role_assignment_granted_by FOREIGN KEY (org_id, granted_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.team_role_assignment ADD CONSTRAINT fk_team_role_assignment_revoked_by FOREIGN KEY (org_id, revoked_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_team_role_assignment_live ON app.team_role_assignment (org_id, team_id) WHERE effective_to IS NULL;
CREATE INDEX ix_team_role_assignment_role ON app.team_role_assignment (org_id, role_id) WHERE effective_to IS NULL;
CREATE INDEX ix_team_role_assignment_site_scope_id ON app.team_role_assignment (org_id, site_scope_id);
CREATE INDEX ix_team_role_assignment_granted_by ON app.team_role_assignment (org_id, granted_by);
CREATE INDEX ix_team_role_assignment_revoked_by ON app.team_role_assignment (org_id, revoked_by) WHERE revoked_by IS NOT NULL;
ALTER TABLE app.team_role_assignment ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.team_role_assignment FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.team_role_assignment AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.team_role_assignment FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.team_role_assignment TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.team_role_assignment FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.team_role_assignment FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.team_role_assignment FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.team_role_assignment FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys();
