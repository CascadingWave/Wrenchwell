using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Isolation;

/// <summary>
/// PDM section 3.5 CI catalog guards G1-G6 (PLT-09, PLT-10, obligation O1). Each guard must return zero rows on the
/// real schema. NC-1 and NC-3 prove the detectors are not blind.
/// </summary>
public sealed class CatalogGuardTests(TestDatabase fx)
{
    private const string TenantSchemas = "'platform','app','audit','rules'";

    public static string G1(string schemas = TenantSchemas) => $"""
        SELECT n.nspname || '.' || c.relname
        FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE c.relkind IN ('r','p') AND n.nspname IN ({schemas})
          AND EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'org_id' AND NOT a.attisdropped)
          AND NOT (c.relrowsecurity AND c.relforcerowsecurity)
        ORDER BY 1
        """;

    private const string G2 = """
        SELECT n.nspname || '.' || c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE c.relrowsecurity AND NOT EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid = c.oid)
        ORDER BY 1
        """;

    private const string G3 = $"""
        SELECT n.nspname || '.' || c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE c.relkind IN ('r','p') AND n.nspname IN ({TenantSchemas})
          AND NOT EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'org_id' AND NOT a.attisdropped)
          AND NOT ((n.nspname || '.' || c.relname) = ANY(@approved))
        ORDER BY 1
        """;

    private const string G4 = "SELECT rolname FROM pg_roles WHERE rolname = ANY(@roles) AND (rolsuper OR rolbypassrls) ORDER BY 1";

    private const string G5 = """
        SELECT table_schema || '.' || table_name || ':' || grantee || ':' || privilege_type FROM information_schema.role_table_grants
        WHERE (grantee IN ('PUBLIC') OR (grantee IN ('ww_app','ww_operator') AND privilege_type IN ('TRUNCATE','REFERENCES','TRIGGER')))
          AND table_schema IN ('platform','app','audit','rules','reporting')
        ORDER BY 1
        """;

    private const string G6 = """
        SELECT table_name || ':' || privilege_type FROM information_schema.role_table_grants
        WHERE table_schema = 'audit' AND table_name LIKE 'audit_event%' AND grantee = 'ww_app'
          AND (privilege_type NOT IN ('SELECT','INSERT') OR table_name <> 'audit_event')
        ORDER BY 1
        """;

    /// <summary>
    /// G3 approved list (PDM section 11): every table without org_id that exists today. The 19 PDM platform-realm
    /// tables plus the EF Core migrations history table. Adding a table here is a reviewed change.
    /// </summary>
    public static readonly string[] ApprovedWithoutOrgId =
    [
        "platform.__ef_migrations_history",
        "platform.import_template",
        "platform.installation_profile",
        "platform.notification_type",
        "platform.operator",
        "platform.operator_action_log",
        "platform.operator_credential",
        "platform.operator_mfa_factor",
        "platform.operator_password_reset_request",
        "platform.operator_recovery_code",
        "platform.operator_session",
        "platform.organization",
        "platform.pack",
        "platform.pack_content_version",
        "platform.pack_flag_definition",
        "platform.permission",
        "platform.platform_job_record",
        "platform.provisioning_template",
        "platform.upgrade_record",
        "rules.record_type",
    ];

    private async Task<List<string>> GuardAsync(string sql, params (string, object?)[] p)
    {
        await using var conn = await fx.OpenAsync(DbRole.Owner);
        return await Sql.RowsAsync(conn, sql, p);
    }

    // PLT-10 AC3: the structural check over the migrated schema finds no org_id table without forced RLS
    [Fact] // PLT-10 / O1: G1 every org_id table has RLS enabled and forced (partitions included)
    public async Task G1_GivenRealSchema_WhenGuardRuns_ThenNoOrgTableLacksForcedRls() => Assert.Empty(await GuardAsync(G1()));

    [Fact] // G2 every RLS table has at least one policy
    public async Task G2_GivenRealSchema_WhenGuardRuns_ThenEveryRlsTableHasAPolicy() => Assert.Empty(await GuardAsync(G2));

    [Fact] // G3 tables without org_id are all on the approved list
    public async Task G3_GivenRealSchema_WhenGuardRuns_ThenEveryTableWithoutOrgIdIsApproved() =>
        Assert.Empty(await GuardAsync(G3, ("approved", ApprovedWithoutOrgId)));

    [Fact] // G3 the approved list equals the generated catalog's no-org tables plus the EF history table (no stale entries)
    public async Task G3_GivenApprovedList_WhenComparedToCatalogAndDatabase_ThenItHasNoStaleEntries()
    {
        var fromCatalog = SchemaCatalog.Tables.Where(t => !t.HasOrgId).Select(t => t.FullName).Append("platform.__ef_migrations_history").Order(StringComparer.Ordinal);
        Assert.Equal(fromCatalog, ApprovedWithoutOrgId.Order(StringComparer.Ordinal));
        var existing = await GuardAsync($"""
            SELECT n.nspname || '.' || c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('r','p') AND n.nspname IN ({TenantSchemas})
              AND NOT EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'org_id' AND NOT a.attisdropped)
            ORDER BY 1
            """);
        Assert.Equal(ApprovedWithoutOrgId.Order(StringComparer.Ordinal), existing.Order(StringComparer.Ordinal));
    }

    [Fact] // G4 / NC-3 role attributes: real roles are clean
    public async Task G4_GivenTheThreeRoles_WhenGuardRuns_ThenNoneIsSuperuserOrBypassesRls()
    {
        Assert.Empty(await GuardAsync(G4, ("roles", new[] { "ww_app", "ww_operator", "ww_owner" })));
        var attrs = await GuardAsync("""
            SELECT rolname FROM pg_roles WHERE rolname IN ('ww_app','ww_operator','ww_owner')
              AND NOT (rolsuper OR rolbypassrls OR rolcreatedb OR rolcreaterole OR rolreplication) AND rolcanlogin ORDER BY 1
            """);
        Assert.Equal(["ww_app", "ww_operator", "ww_owner"], attrs);
    }

    [Fact] // NC-3 the same checker run against the bootstrap superuser reports a violation (checker is not blind)
    public async Task NC3_GivenBootstrapSuperuser_WhenRoleCheckerRuns_ThenItReportsTheViolation()
    {
        await using var conn = await fx.OpenAsync(DbRole.Super);
        var super = await Sql.ScalarAsync<string>(conn, "SELECT current_user");
        Assert.Equal([super], await Sql.RowsAsync(conn, G4, ("roles", new[] { super })));
    }

    [Fact] // G5 no PUBLIC privilege and no TRUNCATE/REFERENCES/TRIGGER for ww_app / ww_operator
    public async Task G5_GivenGrants_WhenGuardRuns_ThenNoPublicOrDangerousPrivilegeExists() => Assert.Empty(await GuardAsync(G5));

    [Fact] // G6 audit_event parent: SELECT/INSERT only for ww_app; partitions: nothing
    public async Task G6_GivenAuditEventAndPartitions_WhenGuardRuns_ThenWwAppOnlySelectsAndInsertsOnTheParent()
    {
        Assert.Empty(await GuardAsync(G6));
        // the guard sees the partitions at all (the default partition plus monthly ones exist)
        var partitions = await GuardAsync("SELECT c.relname FROM pg_inherits i JOIN pg_class c ON c.oid = i.inhrelid WHERE i.inhparent = 'audit.audit_event'::regclass");
        Assert.Contains("audit_event_default", partitions);
        Assert.True(partitions.Count >= 2);
    }

    /// <summary>
    /// NC-1 detector not blind. The probe table app.qa_probe_unisolated(org_id uuid) has no RLS: the unmodified G1
    /// query must return it, then after the drop it must return nothing.
    /// </summary>
    // PLT-10 AC3: a new org_id table without RLS is reported by name
    [Fact]
    public async Task NC1_GivenUnisolatedProbeInTenantSchema_WhenG1Runs_ThenProbeIsDetected_AndAfterDropNothingIs()
    {
        await using var conn = await fx.OpenAsync(DbRole.Owner);
        await Sql.ExecAsync(conn, "CREATE TABLE app.qa_probe_unisolated (org_id uuid)");
        try
        {
            Assert.Equal(["app.qa_probe_unisolated"], await Sql.RowsAsync(conn, G1()));
        }
        finally
        {
            await Sql.ExecAsync(conn, "DROP TABLE app.qa_probe_unisolated");
        }

        Assert.Empty(await Sql.RowsAsync(conn, G1()));
    }

    /// <summary>
    /// NC-1 as written in the PDM: test_support.probe_unisolated. Note: the literal G1 query filters on the four
    /// product schemas, so a probe in test_support is only seen when the guard's schema list includes test_support
    /// (reported as a PDM wording inconsistency). The detector logic itself is the same query.
    /// </summary>
    [Fact]
    public async Task NC1_GivenProbeInTestSupportSchema_WhenG1RunsOverThatSchema_ThenProbeIsDetected()
    {
        await using var conn = await fx.OpenAsync(DbRole.Owner);
        await Sql.ExecAsync(conn, "CREATE SCHEMA IF NOT EXISTS test_support");
        await Sql.ExecAsync(conn, "CREATE TABLE test_support.probe_unisolated (org_id uuid)");
        try
        {
            Assert.Equal(["test_support.probe_unisolated"], await Sql.RowsAsync(conn, G1(TenantSchemas + ",'test_support'")));
            Assert.Empty(await Sql.RowsAsync(conn, G1()));
        }
        finally
        {
            await Sql.ExecAsync(conn, "DROP TABLE test_support.probe_unisolated");
        }

        Assert.Empty(await Sql.RowsAsync(conn, G1(TenantSchemas + ",'test_support'")));
    }

    /// <summary>NC-1 for G3: a table without org_id that is not on the approved list is reported.</summary>
    [Fact]
    public async Task NC1_GivenUnapprovedTableWithoutOrgId_WhenG3Runs_ThenItIsReported()
    {
        await using var conn = await fx.OpenAsync(DbRole.Owner);
        await Sql.ExecAsync(conn, "CREATE TABLE app.qa_probe_no_org (id uuid)");
        try
        {
            Assert.Equal(["app.qa_probe_no_org"], await Sql.RowsAsync(conn, G3, ("approved", ApprovedWithoutOrgId)));
        }
        finally
        {
            await Sql.ExecAsync(conn, "DROP TABLE app.qa_probe_no_org");
        }
    }

    /// <summary>NC for G2/G5: an RLS table without a policy and a PUBLIC grant are both reported.</summary>
    // PLT-10 AC3: a table with RLS enabled but no policy is reported by name
    [Fact]
    public async Task NC_GivenRlsTableWithoutPolicyAndPublicGrant_WhenG2AndG5Run_ThenBothAreReported()
    {
        await using var conn = await fx.OpenAsync(DbRole.Owner);
        await Sql.ExecAsync(conn, "CREATE TABLE app.qa_probe_nopolicy (org_id uuid)");
        try
        {
            await Sql.ExecAsync(conn, "ALTER TABLE app.qa_probe_nopolicy ENABLE ROW LEVEL SECURITY");
            await Sql.ExecAsync(conn, "GRANT SELECT ON app.qa_probe_nopolicy TO PUBLIC");
            Assert.Contains("app.qa_probe_nopolicy", await Sql.RowsAsync(conn, G2));
            Assert.Contains("app.qa_probe_nopolicy:PUBLIC:SELECT", await Sql.RowsAsync(conn, G5));
        }
        finally
        {
            await Sql.ExecAsync(conn, "DROP TABLE app.qa_probe_nopolicy");
        }
    }
}
