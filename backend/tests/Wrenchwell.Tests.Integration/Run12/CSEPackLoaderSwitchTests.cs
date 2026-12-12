using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Wrenchwell.Hosting;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Pack;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 Gate 4 Compliance/Security fix loop, area "pack loader and switch" (QA30 writer F, red first; head 3b26a0b9): cse_report.md CSE-17,
/// CSE-21 (ruling F1063), CSE-27, CSE-28 and CSE-34 (the loader halves). Unit twins: Wrenchwell.Tests.Unit/Run12/CSEPackLoaderUnitTests.cs
/// (CSE-29, CSE-34 log line); structural: Wrenchwell.Tests.Structural/Run12RoundCSEFTests.cs (CSE-30, F1065). QA contract (each lives here
/// once; the Developer honours it or raises it):
/// F17a. (red) A pack with content v1 (effective 2027-01-01, config list &lt;pack&gt;_v1) and v2 (effective 2099-01-01, config list
///       &lt;pack&gt;_v2) switched on 2027-03-10: the switch pins v1 (premise, guard) and the materializers provision v1's content only - the
///       organization has list &lt;pack&gt;_v1 and not &lt;pack&gt;_v2 (today the latest-by-date v2 is materialized; F523 "the version in force").
/// F17b. (red, sibling materializer) The same with v2 carrying a visibility rule (record type &lt;pack&gt;_future): no app.visibility_rule row for
///       it after the switch-on (PackVisibilityRules.cs:127 reads the latest version too).
/// F17c. (guard, cross-org) Bravo switches the pack on; Alpha (pack never switched) has no list of the pack.
/// F21a-e. (red, F1063) The loader refuses a later content version of a pack that weakens a legal-stop setting of a legally required permit
///       template or a regulated clock template, naming the setting in the refusal (code free; nothing of the file stored): a) hot_work_covered
///       min_wait_minutes 30 -> 5; b) cse_entry max_duration_minutes 480 -> 1440 (a raised maximum weakens the duration limit, assumption A3);
///       c) hot_work_covered early_close block -> reason (an override of the wait disables it, assumption A2); d) a regulated clock's
///       hard_max_months 12 -> 24; e) its hard_max_action block -> warn (assumption A2).
/// F21f. (guard, sibling) A later version that tightens the same settings (wait 45, duration 240) loads.
/// F27a. (red) A later layout version of a regulated type that drops lock_on_signing (absent) is refused layout_lock_removed, nothing stored;
///       F27b (red) the same with lock_on_signing false; F27c (guard) a later layout that keeps it loads.
/// F28a. (red) Pack B's file declaring pack A's record type (pack_code B) and appending a layout to it is refused; A's type keeps one layout
///       and no B content version is stored. F28b (red, sibling) the same with a raised retention: no policy version is added to A's type.
///       F28c (guard) pack A itself appends the layout.
/// F34a. (red) A handler failing with a PostgresException (23505, Detail carrying a marker) at registration: the file is refused
///       registration_failed (guard half) and the warning is logged with NO exception object; neither the marker nor the message text is in the
///       rendered line or any structured value; the line names the file, "PostgresException" and "23505" (F1035 sanitized-line standard).
/// F34b. (red, robustness) A file whose content has a duplicate key is refused with a refusal row (never an unhandled ArgumentException
///       escaping the loader; PackContentLoader.cs:183, :119).
/// Cross-organization: F17c only. F21, F27, F28, F34 act on the platform catalog (platform.pack_content_version, rules.record_type), which
/// has no organization: cross-org n/a (platform content).
/// Synthetic data only; fresh pack codes per test (R12Pack L2); fixed instants on R9Clk.Now.
/// </summary>
public sealed class CSEPackLoaderSwitchTests(TestDatabase fx)
{
    private const string Marker = "QA-SECRET-CSE34-Key-L118";
    private const string PgKey = "qa_cse34_pg";

    // ------------------------------------------------------------------------------------------- helpers

    private static Func<string, string> Mutate(Action<JsonObject> change) => text =>
    {
        var root = (JsonNode.Parse(text) as JsonObject)!;
        change(root);
        return root.ToJsonString();
    };

    private static JsonObject Content(JsonObject root) => (JsonObject)root["content"]!;

    private static void Version(JsonObject root, string version, string effectiveFrom)
    {
        var c = Content(root);
        c["version"] = version;
        c["effectiveFrom"] = effectiveFrom;
        c["releasedOn"] = effectiveFrom;
        c["summary"] = $"QA30 CSE fixture version {version}";
    }

    private static JsonObject PermitVersion(JsonObject root, string template) =>
        (JsonObject)Content(root)["permit_templates"]!.AsArray().OfType<JsonObject>().Single(t => (string?)t["code"] == template)["version"]!;

    private static JsonObject Clock(JsonObject root) => Content(root)["clock_templates"]!.AsArray().OfType<JsonObject>().Single();

    private static void ConfigList(JsonObject root, string code) =>
        Content(root)["config_lists"] = new JsonArray(new JsonObject
        {
            ["code"] = code, ["name"] = $"QA30 list {code}", ["kind"] = "type",
            ["values"] = new JsonArray(new JsonObject { ["code"] = "first", ["label"] = "First (QA30)" }),
        });

    /// <summary>A notice-less fixture pack of two content versions: v1 in force from 2027-01-01, v2 only from 2099-01-01.</summary>
    private static async Task<string> TwoVersionPackAsync(Action<JsonObject, string> v2Extra)
    {
        var pack = NewCode();
        await LoadedAsync("notice_v1.pack.json", pack, change: Mutate(r =>
        {
            Content(r).Remove("notices");
            Version(r, "1", "2027-01-01");
            ConfigList(r, pack + "_v1");
        }));
        await LoadedAsync("notice_v1.pack.json", pack, change: Mutate(r =>
        {
            Content(r).Remove("notices");
            Version(r, "2", "2099-01-01");
            ConfigList(r, pack + "_v2");
            v2Extra(r, pack);
        }));
        return pack;
    }

    private static async Task<PackFileOutcome> LoadedAsync(string fixture, string pack, IServiceProvider? services = null, Func<string, string>? change = null)
    {
        var o = await LoadAsync(fixture, pack, services, change);
        Assert.True(o.Outcome == PackFileOutcome.Loaded, $"{fixture} for {pack} loads (set-up premise): {Show(o)}");
        return o;
    }

    private Task<long> ListsAsync(Guid org, string code) => fx.CountAsync(org, "SELECT count(*) FROM app.config_list WHERE code = @c", ("c", code));

    private Task<long> VisibilityRulesAsync(Guid org, string type) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.visibility_rule WHERE subject_kind = 'record_type' AND subject_code = @t AND retired_at IS NULL", ("t", type));

    /// <summary>A refusal of the weakening file: refused, the setting named, and no second content version stored.</summary>
    private async Task WeakeningRefusedAsync(PackFileOutcome o, string pack, string setting, string what)
    {
        var all = (o.Code ?? string.Empty) + " " + string.Join(" | ", o.Problems.Select(p => $"{p.Path} {p.Message}"));
        Assert.True(o.Outcome == PackFileOutcome.Refused, $"{what}: the loader refuses a version that weakens a legal stop (F1063), got {Show(o)}");
        Assert.True(all.Contains(setting, StringComparison.Ordinal), $"{what}: the refusal names the setting {setting}: {all}");
        Assert.Equal(1L, await ContentVersionsAsync(fx, pack));
    }

    // ================================================================================= CSE-17 (switch-on materializers use the pinned version)

    [Fact] // F17a (red): v1 in force, v2 effective 2099 -> the switch pins v1 and the config list materializer provisions v1's list, never v2's
    public async Task CSE17_GivenFutureVersion2_WhenSwitchedOnToday_ThenPinnedVersion1Materialized()
    {
        var pack = await TwoVersionPackAsync((_, _) => { });
        var v1 = await ContentVersionIdAsync(fx, pack, "1");
        var x = await OrgAsync(fx, "cse17a", Utc(2027, 3, 10, 15));
        var packId = await PackIdAsync(fx, pack);
        await R9Calc.OkAsync(await SwitchAsync(x.AdminA, packId, "on", null, "Plant 1 starts the QA30 family (QA)"), "switch on");

        Assert.EndsWith("|on|" + v1, Assert.Single(await OpenRowsAsync(fx, x.Org, packId, null)), StringComparison.Ordinal); // premise: pinned v1
        Assert.True(await ListsAsync(x.Org, pack + "_v2") == 0, "F17a: the list of the not-yet-effective v2 is not provisioned at switch-on (CSE-17)");
        Assert.True(await ListsAsync(x.Org, pack + "_v1") == 1, "F17a: the list of the pinned v1 is provisioned at switch-on (CSE-17)");
    }

    [Fact] // F17b (red, sibling materializer): v2 (effective 2099) carries a visibility rule -> none is written at a switch-on today
    public async Task CSE17_Sibling_GivenFutureVersion2VisibilityRule_WhenSwitchedOnToday_ThenNoRuleWritten()
    {
        var pack = await TwoVersionPackAsync((r, p) => Content(r)["visibility_rules"] = new JsonArray(new JsonObject
        {
            ["record_type"] = p + "_future", ["effect"] = "visible_only", ["roles"] = new JsonArray("Technician"), ["owner_visible"] = true,
        }));
        var x = await OrgAsync(fx, "cse17b", Utc(2027, 3, 10, 15));
        var packId = await PackIdAsync(fx, pack);
        await R9Calc.OkAsync(await SwitchAsync(x.AdminA, packId, "on", null, "Plant 1 starts the QA30 family (QA)"), "switch on");
        Assert.True(await VisibilityRulesAsync(x.Org, pack + "_future") == 0,
            "F17b: the visibility rule of the not-yet-effective v2 is not provisioned at switch-on (PackVisibilityRules.cs:127, CSE-17)");
    }

    [Fact] // F17c (guard, cross-org): Bravo switches the pack on; Alpha, which never switched it on, has no list of the pack
    public async Task CSE17_CrossOrg_GivenBravoSwitchesOn_ThenAlphaHasNoListOfThePack()
    {
        var pack = await TwoVersionPackAsync((_, _) => { });
        var alpha = await OrgAsync(fx, "cse17xa", Utc(2027, 3, 10, 15));
        var bravo = await OrgAsync(fx, "cse17xb", Utc(2027, 3, 10, 15));
        await R9Calc.OkAsync(await SwitchAsync(bravo.AdminA, await PackIdAsync(fx, pack), "on", null, "Bravo starts the QA30 family (QA)"), "Bravo switches on");
        Assert.Equal(0L, await ListsAsync(alpha.Org, pack + "_v1"));
        Assert.Equal(0L, await ListsAsync(alpha.Org, pack + "_v2"));
    }

    // ================================================================================= CSE-21 (F1063: no weakening of a legal-stop setting at load)

    private static async Task<string> PermitPackAsync()
    {
        var pack = NewCode();
        await LoadedAsync(R12Prm.Fixture, pack);
        return pack;
    }

    private static Func<string, string> PermitV2(Action<JsonObject> change) => Mutate(r =>
    {
        Version(r, "2", "2027-02-01");
        change(r);
    });

    [Fact] // F21a (red): hot_work_covered min_wait_minutes 30 -> 5 in a later version is refused naming min_wait_minutes
    public async Task CSE21_GivenLowerFireWatchWait_WhenLoaded_ThenRefusedNamingSetting()
    {
        var pack = await PermitPackAsync();
        var o = await LoadAsync(R12Prm.Fixture, pack, change: PermitV2(r => PermitVersion(r, "hot_work_covered")["min_wait_minutes"] = 5));
        await WeakeningRefusedAsync(o, pack, "min_wait_minutes", "F21a");
    }

    [Fact] // F21b (red): cse_entry max_duration_minutes 480 -> 1440 in a later version is refused naming max_duration_minutes
    public async Task CSE21_GivenRaisedDurationLimit_WhenLoaded_ThenRefusedNamingSetting()
    {
        var pack = await PermitPackAsync();
        var o = await LoadAsync(R12Prm.Fixture, pack, change: PermitV2(r => PermitVersion(r, "cse_entry")["max_duration_minutes"] = 1440));
        await WeakeningRefusedAsync(o, pack, "max_duration_minutes", "F21b");
    }

    [Fact] // F21c (red): hot_work_covered early_close block -> reason (an override of the minimum wait) is refused naming early_close
    public async Task CSE21_GivenEarlyCloseOverride_WhenLoaded_ThenRefusedNamingSetting()
    {
        var pack = await PermitPackAsync();
        var o = await LoadAsync(R12Prm.Fixture, pack, change: PermitV2(r => PermitVersion(r, "hot_work_covered")["early_close"] = "reason"));
        await WeakeningRefusedAsync(o, pack, "early_close", "F21c");
    }

    [Fact] // F21d (red): a regulated clock's hard_max_months 12 -> 24 in a later version is refused naming hard_max_months
    public async Task CSE21_GivenRaisedHardMaximumInterval_WhenLoaded_ThenRefusedNamingSetting()
    {
        var pack = NewCode();
        await LoadedAsync("r3_clock_ok.pack.json", pack);
        var o = await LoadAsync("r3_clock_ok.pack.json", pack, change: Mutate(r =>
        {
            Version(r, "2", "2027-02-01");
            Clock(r)["hard_max_months"] = 24;
        }));
        await WeakeningRefusedAsync(o, pack, "hard_max_months", "F21d");
    }

    [Fact] // F21e (red): a regulated clock's hard_max_action block -> warn in a later version is refused naming hard_max_action
    public async Task CSE21_GivenHardMaximumActionWarn_WhenLoaded_ThenRefusedNamingSetting()
    {
        var pack = NewCode();
        await LoadedAsync("r3_clock_ok.pack.json", pack);
        var o = await LoadAsync("r3_clock_ok.pack.json", pack, change: Mutate(r =>
        {
            Version(r, "2", "2027-02-01");
            Clock(r)["hard_max_action"] = "warn";
        }));
        await WeakeningRefusedAsync(o, pack, "hard_max_action", "F21e");
    }

    [Fact] // F21f (guard, sibling): a later version that tightens the settings (wait 45, duration 240) loads
    public async Task CSE21_Sibling_GivenTighterSettings_WhenLoaded_ThenLoaded()
    {
        var pack = await PermitPackAsync();
        var o = await LoadAsync(R12Prm.Fixture, pack, change: PermitV2(r =>
        {
            PermitVersion(r, "hot_work_covered")["min_wait_minutes"] = 45;
            PermitVersion(r, "cse_entry")["max_duration_minutes"] = 240;
        }));
        Assert.True(o.Outcome == PackFileOutcome.Loaded, $"F21f: tightening a legal stop is allowed: {Show(o)}");
        Assert.Equal(2L, await ContentVersionsAsync(fx, pack));
    }

    // ================================================================================= CSE-27 (a later layout may not drop lock_on_signing)

    private static Func<string, string> Lock(bool? value) => Mutate(r =>
    {
        var layout = Content(r)["record_layouts"]!.AsArray().OfType<JsonObject>().Single();
        if (value is { } v) layout["lock_on_signing"] = v;
        else layout.Remove("lock_on_signing");
    });

    private static async Task<string> LockedTypeAsync()
    {
        var pack = NewCode();
        await LoadedAsync("layouts_v1.pack.json", pack, change: Lock(true));
        return pack;
    }

    private static Task<int> LayoutCountAsync(TestDatabase fx, string type) =>
        OwnerAsync<int>(fx, "SELECT coalesce(jsonb_array_length(layouts), 0) FROM rules.record_type WHERE code = @c", ("c", type));

    [Fact] // F27a (red): layout 2 of the regulated type without lock_on_signing (layout 1 had it) is refused layout_lock_removed; nothing stored
    public async Task CSE27_GivenLaterLayoutWithoutLock_WhenLoaded_ThenRefusedLayoutLockRemoved()
    {
        var pack = await LockedTypeAsync();
        var o = await LoadAsync("layouts_v2.pack.json", pack, change: Lock(null));
        Assert.True(o.Outcome == PackFileOutcome.Refused && (o.Code ?? string.Empty).Contains("layout_lock_removed", StringComparison.Ordinal),
            $"F27a: a later layout dropping lock_on_signing is refused layout_lock_removed (CSE-27): {Show(o)}");
        Assert.Equal(1, await LayoutCountAsync(fx, Rt(pack)));
        Assert.Equal(1L, await ContentVersionsAsync(fx, pack));
    }

    [Fact] // F27b (red): the same with lock_on_signing false
    public async Task CSE27_GivenLaterLayoutWithLockFalse_WhenLoaded_ThenRefusedLayoutLockRemoved()
    {
        var pack = await LockedTypeAsync();
        var o = await LoadAsync("layouts_v2.pack.json", pack, change: Lock(false));
        Assert.True(o.Outcome == PackFileOutcome.Refused && (o.Code ?? string.Empty).Contains("layout_lock_removed", StringComparison.Ordinal),
            $"F27b: lock_on_signing false on a later layout is refused layout_lock_removed (CSE-27): {Show(o)}");
        Assert.Equal(1, await LayoutCountAsync(fx, Rt(pack)));
    }

    [Fact] // F27c (guard, sibling): a later layout that keeps lock_on_signing loads
    public async Task CSE27_Sibling_GivenLaterLayoutKeepingLock_WhenLoaded_ThenLoaded()
    {
        var pack = await LockedTypeAsync();
        var o = await LoadAsync("layouts_v2.pack.json", pack, change: Lock(true));
        Assert.True(o.Outcome == PackFileOutcome.Loaded, $"F27c: {Show(o)}");
        Assert.Equal(2, await LayoutCountAsync(fx, Rt(pack)));
    }

    // ================================================================================= CSE-28 (no pack appends to another pack's record type)

    /// <summary>Pack B's file naming pack A's record type (the fixture's __RT__ = A's type, __PACK__ = B).</summary>
    private static async Task<PackFileOutcome> ForeignAsync(string fixture, string packA, string packB)
    {
        var dir = NewFolder("cse28");
        var text = Fixture(fixture).Replace("__RT__", Rt(packA), StringComparison.Ordinal).Replace("__PACK__", packB, StringComparison.Ordinal);
        await File.WriteAllTextAsync(Path.Combine(dir, packB + ".pack.json"), text);
        var report = await Loader().LoadFolderAsync(dir);
        return Assert.Single(report.Files);
    }

    private static Task<long> PolicyVersionsAsync(TestDatabase fx, string type) =>
        OwnerAsync<long>(fx, """
            SELECT count(*) FROM rules.retention_policy p JOIN rules.record_type t ON t.id = p.record_type_id
            WHERE t.code = @c AND p.org_id IS NULL AND p.scope = 'pack_default'
            """, ("c", type));

    [Fact] // F28a (red): pack B appends a layout to pack A's record type -> refused; A's type keeps one layout; no B content version
    public async Task CSE28_GivenOtherPacksRecordType_WhenLayoutAppended_ThenRefused()
    {
        var a = NewCode();
        await LoadedAsync("layouts_v1.pack.json", a);
        var b = NewCode();
        var o = await ForeignAsync("layouts_v2.pack.json", a, b);
        Assert.True(o.Outcome == PackFileOutcome.Refused, $"F28a: a pack cannot append a layout to another pack's record type (CSE-28): {Show(o)}");
        Assert.Equal(1, await LayoutCountAsync(fx, Rt(a)));
        Assert.Equal(0L, await ContentVersionsAsync(fx, b));
    }

    [Fact] // F28b (red, sibling): pack B raises the retention of pack A's record type -> refused; no policy version added to A's type
    public async Task CSE28_Sibling_GivenOtherPacksRecordType_WhenRetentionVersionAdded_ThenRefused()
    {
        var a = NewCode();
        await LoadedAsync("layouts_v1.pack.json", a);
        var before = await PolicyVersionsAsync(fx, Rt(a));
        var b = NewCode();
        var o = await ForeignAsync("floor_v3_higher.pack.json", a, b);
        Assert.True(o.Outcome == PackFileOutcome.Refused, $"F28b: a pack cannot add a retention version to another pack's record type (CSE-28): {Show(o)}");
        Assert.Equal(before, await PolicyVersionsAsync(fx, Rt(a)));
    }

    [Fact] // F28c (guard, sibling): pack A itself appends layout 2 to its own type
    public async Task CSE28_Sibling_GivenOwnRecordType_WhenLayoutAppended_ThenLoaded()
    {
        var a = NewCode();
        await LoadedAsync("layouts_v1.pack.json", a);
        await LoadedAsync("layouts_v2.pack.json", a);
        Assert.Equal(2, await LayoutCountAsync(fx, Rt(a)));
    }

    // ================================================================================= CSE-34 (sanitized registration log; duplicate keys)

    private sealed record Entry(LogLevel Level, string Category, string Message, Exception? Exception, IReadOnlyList<KeyValuePair<string, object?>> Values);

    private sealed class Capture : ILoggerProvider
    {
        public ConcurrentQueue<Entry> Entries { get; } = new();

        public ILogger CreateLogger(string categoryName) => new L(this, categoryName);

        public void Dispose()
        {
        }

        private sealed class L(Capture owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var values = state is IEnumerable<KeyValuePair<string, object?>> kv ? kv.ToList() : [];
                owner.Entries.Enqueue(new Entry(logLevel, category, formatter(state, exception), exception, values));
            }
        }
    }

    private sealed class Clock0 : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }

    /// <summary>A handler that fails at registration with a PostgresException whose message and Detail carry the marker.</summary>
    private sealed class PgFailingHandler : IPackContentHandler
    {
        public string Key => PgKey;

        public int Order => int.MaxValue;

        public IEnumerable<PackProblem> Validate(string fileName, string path, System.Text.Json.JsonElement value) => [];

        public Task ApplyAsync(PackApplyContext context, System.Text.Json.JsonElement value, CancellationToken ct) =>
            throw new PostgresException($"duplicate key value violates unique constraint \"ux_qa_{Marker}\"", "ERROR", "ERROR", "23505",
                detail: $"Key (code)=({Marker}) already exists.");
    }

    private static (ServiceProvider Sp, Capture Log) PgServices()
    {
        var capture = new Capture();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(capture).SetMinimumLevel(LogLevel.Trace));
        var problems = services.AddWrenchwell(TestEnvironment.Configuration(), "wrenchwell-tests-run12-cse34");
        if (problems.Count > 0) throw new InvalidOperationException("Missing settings: " + string.Join(", ", problems));
        services.AddSingleton<IClock>(new Clock0());
        services.AddSingleton<IPackContentHandler>(new PgFailingHandler());
        return (services.BuildServiceProvider(), capture);
    }

    [Fact] // F34a (red): registration fails with a PostgresException -> refused registration_failed; the warning has no exception object and no marker; names file, type and SqlState
    public async Task CSE34_GivenRegistrationPostgresFailure_WhenLoaded_ThenWarningSanitized()
    {
        var (sp, log) = PgServices();
        await using var _ = sp;
        var pack = NewCode();
        var o = await LoadAsync("notice_v1.pack.json", pack, sp, Mutate(r => Content(r)[PgKey] = new JsonArray()));
        Assert.True(o.Outcome == PackFileOutcome.Refused && o.Code == "pack_content_registration_failed",
            $"F34a premise: the failing registration refuses the file: {Show(o)}");
        var loaderLines = log.Entries.Where(e => e.Category.EndsWith("PackContentLoader", StringComparison.Ordinal) && e.Level >= LogLevel.Warning).ToList();
        var line = loaderLines.FirstOrDefault(e => e.Message.Contains("registration", StringComparison.OrdinalIgnoreCase));
        Assert.True(line is not null, "F34a: the loader logs the registration failure: " + string.Join(" || ", loaderLines.Select(e => e.Message)));
        Assert.True(line!.Exception is null, $"F34a: the registration warning carries no exception object (F1035 sanitized line, CSE-34): {line.Exception?.GetType().Name}");
        foreach (var e in loaderLines)
        {
            Assert.DoesNotContain(Marker, e.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("already exists", e.Message, StringComparison.Ordinal);
            foreach (var v in e.Values) Assert.DoesNotContain(Marker, v.Value?.ToString() ?? string.Empty, StringComparison.Ordinal);
        }

        Assert.Contains("PostgresException", line.Message, StringComparison.Ordinal);
        Assert.Contains("23505", line.Message, StringComparison.Ordinal);
        Assert.Contains(pack, line.Message, StringComparison.Ordinal);
    }

    [Fact] // F34b (red, robustness): a duplicate content key -> a refusal with a refusal row, never an ArgumentException escaping the loader
    public async Task CSE34_GivenDuplicateContentKey_WhenLoaded_ThenRefusedWithRow()
    {
        var pack = NewCode();
        var dir = NewFolder("cse34dup");
        var text = Fill(Fixture("notice_v1.pack.json"), pack).Replace("\"summary\":", "\"summary\": \"QA30 duplicate key\", \"summary\":", StringComparison.Ordinal);
        await File.WriteAllTextAsync(Path.Combine(dir, pack + ".pack.json"), text);
        PackLoadReport? report = null;
        Exception? escaped = null;
        try
        {
            report = await Loader().LoadFolderAsync(dir);
        }
        catch (Exception e)
        {
            escaped = e;
        }

        Assert.True(escaped is null, $"F34b: a duplicate key never escapes the loader as an exception (CSE-34): {escaped?.GetType().Name}");
        var o = Assert.Single(report!.Files);
        Assert.True(o.Outcome == PackFileOutcome.Refused, $"F34b: the file with a duplicate key is refused: {Show(o)}");
        Assert.True(await JobsAsync(fx, ContentRefused, pack) >= 1, "F34b: the refusal is recorded (platform.packcontent.refused)");
        Assert.Equal(0L, await ContentVersionsAsync(fx, pack));
    }
}
