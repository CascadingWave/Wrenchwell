using Npgsql;

namespace Wrenchwell.Data.Setup;

/// <summary>One line of bootstrap-verify: a check, its subject (a role, a table class or the server) and PASS or FAIL.</summary>
public sealed record VerifyLine(string Check, string Subject, bool Pass, string Detail);

/// <summary>The result of bootstrap-verify: every line, and Passed only when no line failed.</summary>
public sealed record DatabaseVerifyReport(IReadOnlyList<VerifyLine> Lines)
{
    public bool Passed => Lines.Count > 0 && Lines.All(l => l.Pass);
}

/// <summary>
/// Run 18 E1a B2 (F1958, F1959): checks that an installed database gives the security result of the superuser bootstrap:
/// the app roles are neither superuser nor BYPASSRLS (nor CREATEROLE, CREATEDB, REPLICATION) and are not members of a role
/// that is (or of a predefined all-data or server-file role), ww_reporting does not log in, every organization-owned table has
/// row level security enabled and forced, every table with row level security has a policy, PUBLIC holds no table grant,
/// the database belongs to ww_owner and PUBLIC cannot connect, and the server is PostgreSQL 18.6 or later with every
/// required extension present (none today). Runs as ww_owner (catalog reads only; it changes nothing).
/// </summary>
public static class DatabaseVerify
{
    /// <summary>PostgreSQL 18.6 (server_version_num).</summary>
    public const int MinimumServerVersion = 180006;

    /// <summary>Extensions the product needs (none: the migrations use built-in PostgreSQL 18 functions; structural tests forbid CREATE EXTENSION).</summary>
    public static readonly IReadOnlyList<string> RequiredExtensions = [];

    /// <summary>The login roles of the product and the NOLOGIN BI read role.</summary>
    public static readonly IReadOnlyList<(string Role, bool Login)> ProductRoles =
        [("ww_owner", true), ("ww_app", true), ("ww_operator", true), (DatabaseSetup.ReportingRole, false)];

    /// <summary>Predefined or managed-service roles an app role must never belong to (they read or write past row level security, or act as an administrator).</summary>
    public static readonly IReadOnlyList<string> PrivilegedRoles =
        ["pg_read_all_data", "pg_write_all_data", "pg_read_server_files", "pg_write_server_files", "pg_execute_server_program", "rds_superuser", "azure_pg_admin"];

    private const string TenantSchemas = "'platform','app','audit','rules'";

    public static async Task<DatabaseVerifyReport> VerifyAsync(DatabaseOptions db, IReadOnlyCollection<string>? extraRoles = null, CancellationToken ct = default)
    {
        var name = db.RequireName();
        var lines = new List<VerifyLine>();
        await using var conn = new NpgsqlConnection(db.OwnerConnectionString("wrenchwell-verify"));
        await conn.OpenAsync(ct);

        var version = await DatabaseSetup.ScalarAsync<string>(conn, "SELECT current_setting('server_version_num')", ct);
        var versionNum = int.TryParse(version, out var v) ? v : 0;
        lines.Add(new("server version", "server", versionNum >= MinimumServerVersion,
            versionNum >= MinimumServerVersion ? $"PostgreSQL {versionNum} (18.6 or later required)" : $"PostgreSQL {versionNum} is older than 18.6"));
        foreach (var ext in RequiredExtensions)
        {
            var present = await DatabaseSetup.ScalarAsync<bool>(conn, "SELECT EXISTS (SELECT 1 FROM pg_extension WHERE extname = @e)", ct, ("e", ext));
            lines.Add(new("extension", ext, present, present ? "installed" : "missing: allow-list it with the service and create it"));
        }

        if (RequiredExtensions.Count == 0) lines.Add(new("extension", "required extensions", true, "none required"));

        var roles = ProductRoles.Select(r => (r.Role, Login: (bool?)r.Login))
            .Concat((extraRoles ?? []).Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => (Role: r.Trim(), Login: (bool?)null)))
            .DistinctBy(r => r.Role, StringComparer.Ordinal).ToList();
        foreach (var (role, login) in roles)
        {
            lines.AddRange(await RoleLinesAsync(conn, role, login, ct));
        }

        var owner = await DatabaseSetup.ScalarAsync<string?>(conn,
            "SELECT pg_get_userbyid(datdba)::text FROM pg_database WHERE datname = current_database()", ct);
        lines.Add(new("database owner", name, owner == "ww_owner", owner == "ww_owner" ? "owned by ww_owner" : $"owned by {owner ?? "(unknown)"}, expected ww_owner"));
        var publicConnect = await DatabaseSetup.ScalarAsync<bool>(conn, "SELECT has_database_privilege('public', current_database(), 'CONNECT')", ct);
        lines.Add(new("database connect", name, !publicConnect, publicConnect ? "PUBLIC can connect" : "PUBLIC cannot connect"));

        var unforced = await ListAsync(conn, $"""
            SELECT n.nspname || '.' || c.relname
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('r','p') AND n.nspname IN ({TenantSchemas})
              AND EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'org_id' AND NOT a.attisdropped)
              AND NOT (c.relrowsecurity AND c.relforcerowsecurity)
            ORDER BY 1
            """, ct);
        var orgTables = await DatabaseSetup.ScalarAsync<long>(conn, $"""
            SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('r','p') AND n.nspname IN ({TenantSchemas})
              AND EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'org_id' AND NOT a.attisdropped)
            """, ct);
        lines.Add(new("row level security forced", "organization-owned tables", unforced.Count == 0 && orgTables > 0,
            unforced.Count == 0 ? $"{orgTables} tables enable and force row level security" : "not forced: " + string.Join(", ", unforced.Take(20))));
        var noPolicy = await ListAsync(conn, """
            SELECT n.nspname || '.' || c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relrowsecurity AND NOT EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid = c.oid)
            ORDER BY 1
            """, ct);
        lines.Add(new("row level security policy", "tables with row level security", noPolicy.Count == 0,
            noPolicy.Count == 0 ? "every such table has a policy" : "no policy: " + string.Join(", ", noPolicy.Take(20))));
        // Gate 4 (CSE-B-5): from the access lists themselves (grantee 0 = PUBLIC), whoever made the grant
        var publicGrants = await ListAsync(conn, """
            SELECT DISTINCT n.nspname || '.' || c.relname || ':' || a.privilege_type
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace, LATERAL aclexplode(c.relacl) a
            WHERE a.grantee = 0 AND n.nspname IN ('platform','app','audit','rules','reporting') AND c.relkind IN ('r','p','v','m')
            ORDER BY 1
            """, ct);
        lines.Add(new("table grants", "PUBLIC", publicGrants.Count == 0,
            publicGrants.Count == 0 ? "PUBLIC holds no table grant" : "PUBLIC grants: " + string.Join(", ", publicGrants.Take(20))));
        // Gate 4 (CSE-B-1): nobody but the owner itself may act as ww_owner (INHERIT or SET membership); a managed administrator keeps only
        // the ADMIN option it got when it created the role, which is listed here too
        var ownerMembers = await ListAsync(conn, """
            SELECT m.rolname::text || CASE WHEN am.inherit_option THEN ' (INHERIT)' ELSE '' END || CASE WHEN am.set_option THEN ' (SET)' ELSE '' END
            FROM pg_auth_members am JOIN pg_roles r ON r.oid = am.roleid JOIN pg_roles m ON m.oid = am.member
            WHERE r.rolname = 'ww_owner' AND (am.inherit_option OR am.set_option)
            ORDER BY 1
            """, ct);
        lines.Add(new("owner membership", "ww_owner", ownerMembers.Count == 0,
            ownerMembers.Count == 0 ? "no role can act as ww_owner (no INHERIT or SET membership)" : "can act as ww_owner: " + string.Join(", ", ownerMembers)));
        var productInProduct = await ListAsync(conn, """
            SELECT m.rolname::text || ' in ' || r.rolname::text
            FROM pg_auth_members am JOIN pg_roles r ON r.oid = am.roleid JOIN pg_roles m ON m.oid = am.member
            WHERE r.rolname IN ('ww_owner','ww_app','ww_operator','ww_reporting') AND m.rolname IN ('ww_owner','ww_app','ww_operator','ww_reporting')
            ORDER BY 1
            """, ct);
        lines.Add(new("role memberships", "product roles", productInProduct.Count == 0,
            productInProduct.Count == 0 ? "no product role is a member of another" : "member of another product role: " + string.Join(", ", productInProduct)));
        return new DatabaseVerifyReport(lines);
    }

    private static async Task<IReadOnlyList<VerifyLine>> RoleLinesAsync(NpgsqlConnection conn, string role, bool? login, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT rolsuper, rolbypassrls, rolcreaterole, rolcreatedb, rolreplication, rolcanlogin FROM pg_roles WHERE rolname = @r", conn);
        cmd.Parameters.AddWithValue("r", role);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return [new("role attributes", role, false, "role does not exist")];
        var bad = new List<string>();
        if (r.GetBoolean(0)) bad.Add("SUPERUSER");
        if (r.GetBoolean(1)) bad.Add("BYPASSRLS");
        if (r.GetBoolean(2)) bad.Add("CREATEROLE");
        if (r.GetBoolean(3)) bad.Add("CREATEDB");
        if (r.GetBoolean(4)) bad.Add("REPLICATION");
        var canLogin = r.GetBoolean(5);
        if (login is { } expected && canLogin != expected) bad.Add(expected ? "NOLOGIN (expected LOGIN)" : "LOGIN (expected NOLOGIN)");
        await r.CloseAsync();
        var attributes = new VerifyLine("role attributes", role, bad.Count == 0,
            bad.Count == 0 ? "not superuser, no BYPASSRLS, CREATEROLE, CREATEDB or REPLICATION" + (login is null ? "" : canLogin ? ", LOGIN" : ", NOLOGIN") : "has " + string.Join(", ", bad));

        await using var m = new NpgsqlCommand("""
            SELECT g.rolname::text FROM pg_roles g
            WHERE g.rolname <> @r AND pg_has_role(@r, g.oid, 'MEMBER')
              AND (g.rolsuper OR g.rolbypassrls OR g.rolname = ANY(@p))
            ORDER BY 1
            """, conn);
        m.Parameters.AddWithValue("r", role);
        m.Parameters.AddWithValue("p", PrivilegedRoles.ToArray());
        var groups = new List<string>();
        await using (var mr = await m.ExecuteReaderAsync(ct))
        {
            while (await mr.ReadAsync(ct)) groups.Add(mr.GetString(0));
        }

        var membership = new VerifyLine("role memberships", role, groups.Count == 0,
            groups.Count == 0 ? "member of no superuser, BYPASSRLS or all-data role" : "member of " + string.Join(", ", groups));
        return [attributes, membership];
    }

    private static async Task<List<string>> ListAsync(NpgsqlConnection conn, string sql, CancellationToken ct)
    {
        var list = new List<string>();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(r.GetString(0));
        return list;
    }
}
