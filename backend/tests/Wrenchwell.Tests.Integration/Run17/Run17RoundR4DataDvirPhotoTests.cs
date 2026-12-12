using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F2;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>
/// Run 17 R4, S17-16 (security review, Low, Plausible; QA red first, tests only, grounded at 89d6c1fd). FleetDriverService.CheckDefectsAsync
/// (FleetDriverService.cs:764) copies a defect's PhotoFileId into the regulated DVIR defect entry (WriteDefectsAsync :819, photo_file_id) without
/// any check: an unknown id, another person's file or a held file is stored on the signed record.
/// CONTRACT: a DVIR defect's photoFileId must be a file of the caller's own upload (created by the caller, not attached to another record) that is
/// not held (FileScan.IsHeld: pending_scan or infected); otherwise POST /fleet/dvir answers 422 (at defects[i].photoFileId) and nothing is stored
/// (no DVIR record). No route uploads a DVIR photo today (the web and mobile clients send photoFileId null), so the files are planted by SQL as
/// the superuser (setup only): the control is a stored, unscanned staff file created by the driver and attached to nothing (flagged assumption: a
/// fix that demands an attachment to the DVIR itself needs an upload route first; the Developer rules on it at the fix).
/// World: the Run 13 R2 DVIR world (badge driver Jamal at Depot North, tractor T-114, administrator Dana). Synthetic data only.
/// </summary>
public sealed class Run17RoundR4DataDvirPhotoTests(TestDatabase fx)
{
    /// <summary>A file_object row of the organization created by <paramref name="by"/> (scan state <paramref name="scan"/>, attached to nothing); its id.</summary>
    private async Task<Guid> FileAsync(Guid org, Guid by, string scan = "not_scanned", string name = "defect-photo.jpg")
    {
        var id = Guid.CreateVersion7();
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.file_object (org_id, id, original_name, content_type, size_bytes, sha256, storage_key, scan_status, created_by, updated_by)
            VALUES (@o, @i, @n, 'image/jpeg', 2048, @h, @k, @s, @b, @b)
            """, ("o", org), ("i", id), ("n", name), ("h", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(id.ToByteArray()))),
            ("k", $"{org}/r17r4/{id:N}"), ("s", scan), ("b", by));
        return id;
    }

    private static Dictionary<string, object?> BodyWithPhoto(Dv d, Guid photo) =>
        DvirBody(d.T114, Run9.R9Clk.Now, [TireBulge], d.Jamal.Pin, change: b => ((Dictionary<string, object?>[])b["defects"]!)[0]["photoFileId"] = photo);

    private async Task AssertRefusedAsync(Dv d, Guid photo, string what)
    {
        var before = await DvirCountAsync(fx, d.Org, d.T114);
        var res = await PostAsync(d.Jamal.Client, BodyWithPhoto(d, photo));
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == (HttpStatusCode)422, $"{what}: expected 422, got {(int)res.StatusCode}: {body}");
        Assert.Contains("photoFileId", body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await DvirCountAsync(fx, d.Org, d.T114));
        Assert.Equal(0L, await fx.CountAsync(d.Org, "SELECT count(*) FROM app.pack_record_entry WHERE fields::text LIKE @p", ("p", $"%{photo}%")));
    }

    // Expected red (89d6c1fd): the photo id is not checked: 201 and the defect entry names it.
    [Fact] // S17-16 (red first): Jamal's defect report names a photo id that is no file at all: 422 at photoFileId; no DVIR, no entry names the id
    public async Task S17_16_GivenUnknownPhotoId_WhenDvirPosted_Then422AndNothingStored()
    {
        var d = await DvirWorldAsync(fx, "r17r4-ph1");
        await MoveAsync(fx, d.W, At(3, 8, 7, 30));

        await AssertRefusedAsync(d, Guid.CreateVersion7(), "an unknown photo id");
    }

    // Expected red (89d6c1fd): another person's file of the organization passes.
    [Fact] // S17-16 (red first): the photo id is a file uploaded by Dana (another person of the organization): 422; nothing stored
    public async Task S17_16_GivenAnotherPersonsFile_WhenDvirPosted_Then422AndNothingStored()
    {
        var d = await DvirWorldAsync(fx, "r17r4-ph2");
        await MoveAsync(fx, d.W, At(3, 8, 7, 30));
        var danas = await FileAsync(d.Org, d.W.X.AdminAId, name: "dana-photo.jpg");

        await AssertRefusedAsync(d, danas, "another person's file");
    }

    // Expected red (89d6c1fd): the held state is not read.
    [Fact] // S17-16 (red first): the photo id is Jamal's own upload still held (pending_scan): 422; nothing stored
    public async Task S17_16_GivenHeldFile_WhenDvirPosted_Then422AndNothingStored()
    {
        var d = await DvirWorldAsync(fx, "r17r4-ph3");
        await MoveAsync(fx, d.W, At(3, 8, 7, 30));
        var held = await FileAsync(d.Org, d.Jamal.Id, scan: "pending_scan", name: "held-photo.jpg");

        await AssertRefusedAsync(d, held, "a held file");
    }

    [Fact] // S17-16 (control, green today and after; assumption flagged in the header): the photo id is Jamal's own stored upload attached to nothing: 201 and the defect entry names it
    public async Task S17_16_Control_GivenOwnUpload_WhenDvirPosted_ThenStored()
    {
        var d = await DvirWorldAsync(fx, "r17r4-ph4");
        await MoveAsync(fx, d.W, At(3, 8, 7, 30));
        var own = await FileAsync(d.Org, d.Jamal.Id, name: "own-photo.jpg");

        var res = await PostAsync(d.Jamal.Client, BodyWithPhoto(d, own));

        Assert.True(res.StatusCode == HttpStatusCode.Created, $"Jamal's report with his own photo: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(1L, await fx.CountAsync(d.Org, "SELECT count(*) FROM app.pack_record_entry WHERE fields::text LIKE @p", ("p", $"%{own}%")));
    }
}
