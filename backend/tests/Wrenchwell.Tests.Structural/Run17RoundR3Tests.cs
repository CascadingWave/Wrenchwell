namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 17 R3 (native mobile; FX17-23, FX17-27, FX17-28), the structural cases of the round in ONE class (run.ps1 shard check: Run17RoundR3).
/// Each case reads repository text; red first:
/// S1 FX17-27 / F1911 (RS, licence): mobile/LICENSE has the same text as the repository root LICENSE (the product licence, FSL); the Expo
///    template MIT text is no longer the app's licence; the Expo template MIT notice is kept as a third-party notice in
///    mobile/THIRD_PARTY_NOTICES.md ("Copyright (c) 2015-present 650 Industries, Inc." and the MIT permission grant).
/// S2 FX17-28: docs/install/mobile-verification-checklist.md exists, names sign-in, offline, sync, photo, PIN, biometric, push and scan, and
///    says the app was "verified by automated tests and simulators only".
/// S3 FX17-23 (K8-135): docs/requirements/entries/MOB-17.md AC4 is reworded to the stepper.
/// Line endings are normalised (CRLF/LF) and trailing whitespace trimmed before comparing licence texts.
/// </summary>
public sealed class Run17RoundR3Tests
{
    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string ReadOrFail(string path)
    {
        Assert.True(File.Exists(path), $"{Path.GetFileName(path)} exists ({path})");
        return File.ReadAllText(path);
    }

    private static string Normalise(string text) => string.Join('\n', text.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd())).Trim();

    // F1924 (disclosed same-round adaptation of the two QA cases above, RS licence): the repository has never had a root LICENSE and no FSL
    // text exists in it; writing licence text from memory would invent a legal document, so the root LICENSE is an owed item for the licensor.
    // While it is absent: known-issues.md records it as owed and mobile/LICENSE names the FSL and points to the root file. Once a root LICENSE
    // exists: it is not the Expo text, and mobile/LICENSE either carries the same text or points to it by name (both checks then apply).
    [Fact]
    public void S1_FX17_27_root_LICENSE_exists_as_the_product_licence_or_is_recorded_as_owed()
    {
        var path = Path.Combine(RepoRoot, "LICENSE");
        if (!File.Exists(path))
        {
            var known = ReadOrFail(Path.Combine(RepoRoot, "docs", "release", "known-issues.md"));
            Assert.Contains("root LICENSE", known, StringComparison.Ordinal);
            Assert.Contains("owed", known, StringComparison.OrdinalIgnoreCase);
            return;
        }

        var root = File.ReadAllText(path);
        Assert.False(string.IsNullOrWhiteSpace(root), "the root LICENSE is not empty");
        Assert.DoesNotContain("650 Industries", root);
    }

    [Fact]
    public void S1_FX17_27_mobile_LICENSE_names_the_product_licence_and_the_root_text()
    {
        var mobile = ReadOrFail(Path.Combine(RepoRoot, "mobile", "LICENSE"));
        var path = Path.Combine(RepoRoot, "LICENSE");
        if (File.Exists(path) && Normalise(File.ReadAllText(path)) == Normalise(mobile)) return; // the same text: nothing more to say
        Assert.Contains("Functional Source License", mobile, StringComparison.Ordinal);
        Assert.Contains("LICENSE file at the root", mobile, StringComparison.Ordinal);
    }

    [Fact]
    public void S1_FX17_27_mobile_LICENSE_is_no_longer_the_Expo_template_MIT_text()
    {
        var mobile = ReadOrFail(Path.Combine(RepoRoot, "mobile", "LICENSE"));
        Assert.DoesNotContain("650 Industries", mobile);
        Assert.False(mobile.TrimStart().StartsWith("The MIT License", StringComparison.Ordinal), "mobile/LICENSE does not start with the MIT header");
    }

    [Fact]
    public void S1_FX17_27_the_Expo_template_MIT_notice_is_kept_as_a_third_party_notice()
    {
        var notices = ReadOrFail(Path.Combine(RepoRoot, "mobile", "THIRD_PARTY_NOTICES.md"));
        Assert.Contains("Copyright (c) 2015-present 650 Industries, Inc.", notices);
        Assert.Contains("MIT", notices);
        Assert.Contains("Permission is hereby granted, free of charge", notices);
    }

    [Fact]
    public void S2_FX17_28_mobile_verification_checklist_names_every_area_and_the_verification_basis()
    {
        var text = ReadOrFail(Path.Combine(RepoRoot, "docs", "install", "mobile-verification-checklist.md"));
        var lower = text.ToLowerInvariant();
        string[] areas = ["sign-in", "offline", "sync", "photo", "pin", "biometric", "push", "scan"];
        var missing = areas.Where(a => !(a == "pin" ? text.Contains("PIN", StringComparison.Ordinal) : lower.Contains(a))).ToList();
        Assert.True(missing.Count == 0, "checklist names every area; missing: " + string.Join(", ", missing));
        Assert.Contains("verified by automated tests and simulators only", lower);
    }

    [Fact]
    public void S3_FX17_23_MOB_17_AC4_is_reworded_to_the_stepper()
    {
        var text = ReadOrFail(Path.Combine(RepoRoot, "docs", "requirements", "entries", "MOB-17.md")).Replace("\r\n", "\n");
        var start = text.IndexOf("### MOB-17-AC4", StringComparison.Ordinal);
        Assert.True(start >= 0, "MOB-17.md has a ### MOB-17-AC4 section");
        var next = text.IndexOf("\n#", start + 5, StringComparison.Ordinal);
        var ac4 = next < 0 ? text[start..] : text[start..next];
        Assert.Contains("stepper", ac4, StringComparison.OrdinalIgnoreCase);
    }
}
