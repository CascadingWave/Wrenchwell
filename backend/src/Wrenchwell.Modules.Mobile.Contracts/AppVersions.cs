namespace Wrenchwell.Modules.Mobile.Contracts;

/// <summary>
/// Version comparison (MOB-28): dotted numeric segments compared left to right; a missing segment is zero. An
/// unparseable version counts as BELOW any minimum (fail closed, R8-09); null is handled by the gate (PS4: 400).
/// </summary>
public static class AppVersions
{
    public static bool IsBelow(string? version, string minimum)
    {
        if (string.IsNullOrWhiteSpace(version)) return true;
        var v = Parts(version);
        var m = Parts(minimum);
        if (v is null) return true; // unparseable = below (fail closed)
        if (m is null) return false; // an unparseable minimum gates nobody
        for (var i = 0; i < Math.Max(v.Length, m.Length); i++)
        {
            var a = i < v.Length ? v[i] : 0;
            var b = i < m.Length ? m[i] : 0;
            if (a != b) return a < b;
        }

        return false;
    }

    private static int[]? Parts(string s)
    {
        var core = s.Trim();
        var cut = core.IndexOfAny(['-', '+']); // 1.2.0-beta compares as 1.2.0
        if (cut > 0) core = core[..cut];
        var parts = core.Split('.');
        if (parts.Length is 0 or > 4) return null;
        var result = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], out result[i]) || result[i] < 0) return null;
        }

        return result;
    }
}
