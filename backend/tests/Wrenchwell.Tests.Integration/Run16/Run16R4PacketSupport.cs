using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Food;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using G = Wrenchwell.Tests.Integration.Run15.R15g;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R4 QA helpers for the instrument packet's Food sections (FX16-22 corrective actions and hidden record types, FX16-23 readings and the
/// request site; FoodR8Packet.cs FoodInstrumentPacket.GatherAsync). Two ways in: the packet route (R15h.PacketZipAsync, the requester's own
/// rights: records.export at the instrument's site and reports.export, assets.view) and the service seam (the registered FoodInstrumentPacket
/// gathered for a named requester and site inside the organization's unit of work, so the site the core passes can be chosen; the core passes
/// the instrument's own site, RecordPacketService / PacketSafetyKinds.VisibleSiteAsync). Records and readings are set-up data written by SQL
/// (persisted edge state): Food corrective actions and corrections naming the instrument (pack_record.asset_id), and work-order steps whose
/// instrument_asset_id names it. Synthetic data only.
/// </summary>
public static class R16R4Packet
{
    /// <summary>The rights a packet requester holds at the sites given (every section readable; the packet route's rights).</summary>
    public static readonly string[] PacketVerbs =
        ["assets.view", "inventory.view", "work_orders.view", "pack_records.view", "reviews.view", "records.export", "reports.export", "reports.view"];

    public const string CorrectiveActions = "corrective_actions";
    public const string Readings = "readings_by_instrument";
    public const string ReviewTasks = "review_tasks";

    /// <summary>A person holding <paramref name="verbs"/> through a role of their own (never shared with another person of the test) at <paramref name="sites"/>.</summary>
    public static async Task<(R2Pack.Person P, Guid Role)> PersonAsync(TestDatabase fx, E.W w, string who, Guid[] sites, params string[] verbs)
    {
        var role = await Run2.CustodyQa.CustomRoleAsync(w.Priya, $"{who} packet role {R9Clk.Hex(4)}", verbs);
        return (await R2Pack.PersonAsync(fx, w.X, role, who, sites), role);
    }

    /// <summary>A Food pack record of <paramref name="typeCode"/> at <paramref name="site"/> naming <paramref name="asset"/> (asset_id); its id.</summary>
    public static async Task<Guid> RecordOnAsync(TestDatabase fx, E.W w, string typeCode, Guid site, Guid asset, string title)
    {
        var id = Guid.CreateVersion7();
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pack_record (org_id, id, record_type_id, site_id, asset_id, title, status, created_at, created_by, updated_at, updated_by)
            VALUES (@o, @i, @t, @s, @a, @title, 'draft', now(), @u, now(), @u)
            """, ("o", w.Org), ("i", id), ("t", await fx.RecordTypeIdAsync(w.Org, E.C(w, typeCode))), ("s", site), ("a", asset), ("title", title), ("u", w.PriyaId));
        return id;
    }

    /// <summary>A started work order at the site of <paramref name="line"/> with one check step labelled <paramref name="label"/> whose reading names <paramref name="instrument"/>; the step id.</summary>
    public static async Task<Guid> ReadingAsync(TestDatabase fx, E.W w, R6Q.AssetRef line, Guid instrument, string label)
    {
        var template = await G.ChecklistAsync(w, "Readings " + label, R4aQa.Step("check", label));
        var wo = await E.OrderWithAsync(fx, w, line, template);
        var step = await R4aQa.StepIdAsync(w.Priya, wo, label);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order_step SET instrument_asset_id = @i WHERE id = @s", ("i", instrument), ("s", step));
        return step;
    }

    /// <summary>The Food instrument sections gathered for <paramref name="requester"/> at <paramref name="site"/> (the service seam).</summary>
    /// F1860 (disclosed same-round test fix): gathered on R9Clk.JobServices (the pinned run clock), so the requester's role grants, dated by that
    /// clock, are in force as on the packet route (fx.RunAsync used the real clock: every section came back empty)
    public static Task<IReadOnlyList<PacketSectionRows>> GatherAsync(TestDatabase fx, Guid org, Guid asset, Guid requester, Guid site) =>
        R9Clk.JobServices.GetRequiredService<Wrenchwell.Hosting.IUnitOfWork>().RunAsync(org, async sp =>
        {
            var food = sp.GetServices<IInstrumentPacketSections>().OfType<FoodInstrumentPacket>().Single();
            return await food.GatherAsync(new InstrumentPacketRequest(asset, requester, site, R9Clk.Now));
        }, CancellationToken.None);

    public static List<JsonObject> Rows(IReadOnlyList<PacketSectionRows> sections, string section) =>
        [.. sections.Where(s => s.Section == section).SelectMany(s => s.Rows)];

    public static List<string> Texts(IReadOnlyList<PacketSectionRows> sections, string section, string key) =>
        [.. Rows(sections, section).Select(r => (string?)r[key]).OfType<string>()];

    /// <summary>Every row and trail id of every section as one text (an id or a title found anywhere).</summary>
    public static string All(IReadOnlyList<PacketSectionRows> sections) =>
        string.Join("\n", sections.SelectMany(s => s.Rows.Select(r => r.ToJsonString()).Concat(s.TrailIds.Select(i => i.ToString()))));

    /// <summary>The instrument packet requested through the route by <paramref name="c"/>; every ZIP entry joined (asserts it completed).</summary>
    public static async Task<string> PacketTextAsync(Guid org, ApiClient c, Guid instrument)
    {
        var (job, files) = await R15h.PacketZipAsync(org, c, R15h.InstrumentKind, instrument);
        Assert.True(files is not null, "the instrument packet completed: " + job.ToJsonString());
        return string.Join("\n", files!.Values);
    }
}
