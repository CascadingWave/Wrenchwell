using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Infrastructure.R5Imports;

namespace Wrenchwell.Tests.Integration.Usability;

/// <summary>
/// UX1 Round B, contract E (UI Standard v2 rule 9.3), server sort on three paged list endpoints that page on the server:
/// GET /assets (Run 1 default: tag ascending), GET /users (Run 1 default: name ascending) and GET /imports (Run 1 default:
/// newest first). With sort and dir the page is ordered by the column, asc and desc differ and are each ordered; an
/// unknown sort (or a column that is not whitelisted) is 422 problem+json (F20); without sort the Run 1 order is kept.
/// </summary>
/// <remarks>
/// contract assumptions: the sort keys are the list item's JSON field names - assets "name" and "tag", users "name" and
/// "email", imports "fileName"; an unknown dir value is also 422. The probe names use one letter case so the database
/// collation and ordinal order agree.
/// </remarks>
public sealed class SortTests(TestDatabase fx)
{
    private static readonly string[] Names = ["Sortprobe Alpha", "Sortprobe Bravo", "Sortprobe Charlie"];

    // ---------------------------------------------------------------- assets

    private static async Task<ApiClient> AssetsAsync(TestDatabase db, string key)
    {
        var o = await R2.OrgAsync(db, key);
        var s = await db.StructureAsync(o);
        var admin = await db.AdminAsync(o);
        // tags chosen so that the tag order (Run 1 default) differs from both name orders: Charlie, Alpha, Bravo
        await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, Names[0], "SRT-2"));
        await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, Names[1], "SRT-3"));
        await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, Names[2], "SRT-1"));
        return admin;
    }

    [Fact] // contract E: GET /assets?sort=name&dir=asc|desc orders by name both ways; sort=tag&dir=desc by tag descending; absent sort keeps tag ascending
    public async Task Assets_GivenSortAndDir_WhenListing_ThenOrderedAndDefaultUnchanged()
    {
        var admin = await AssetsAsync(fx, "ux1b-sort-assets");
        const string q = "/api/v1/assets?search=Sortprobe&pageSize=50";

        var asc = await UxB.ColumnAsync(admin, q + "&sort=name&dir=asc", "name");
        var desc = await UxB.ColumnAsync(admin, q + "&sort=name&dir=desc", "name");
        Assert.Equal(Names, asc);
        Assert.Equal(Enumerable.Reverse(Names), desc);
        Assert.NotEqual(asc, desc);

        Assert.Equal(["SRT-3", "SRT-2", "SRT-1"], await UxB.ColumnAsync(admin, q + "&sort=tag&dir=desc", "tag"));
        Assert.Equal(["SRT-1", "SRT-2", "SRT-3"], await UxB.ColumnAsync(admin, q + "&sort=tag&dir=asc", "tag"));

        // Run 1 default (no sort): tag ascending -> Charlie, Alpha, Bravo
        Assert.Equal(["Sortprobe Charlie", "Sortprobe Alpha", "Sortprobe Bravo"], await UxB.ColumnAsync(admin, q, "name"));
    }

    [Theory] // contract E: an unknown or not-whitelisted sort column is 422 (problem+json with errors); so is an unknown dir
    [InlineData("sort=bogus&dir=asc")]
    [InlineData("sort=org_id&dir=asc")]
    [InlineData("sort=name%3Bdrop%20table%20app.asset&dir=asc")]
    [InlineData("sort=name&dir=sideways")]
    public async Task Assets_GivenUnknownSort_WhenListing_Then422(string query)
    {
        var o = await R2.OrgAsync(fx, "ux1b-sort-a422");
        var admin = await fx.AdminAsync(o);
        var problem = await Ux.ProblemAsync(await admin.GetAsync("/api/v1/assets?" + query), HttpStatusCode.UnprocessableEntity);
        Assert.NotNull(problem["errors"]);
        await R2.OkJsonAsync(await admin.GetAsync("/api/v1/assets?sort=name&dir=asc")); // control
    }

    // ---------------------------------------------------------------- users

    [Fact] // contract E: GET /users?sort=name|email&dir=asc|desc; absent sort keeps name ascending (Run 1)
    public async Task Users_GivenSortAndDir_WhenListing_ThenOrderedAndDefaultUnchanged()
    {
        var o = await R2.OrgAsync(fx, "ux1b-sort-users");
        var admin = await fx.AdminAsync(o);
        // emails in the opposite order of the names
        var prefixes = new[] { "zz", "mm", "aa" };
        for (var i = 0; i < Names.Length; i++)
        {
            await fx.CreateUserAsync(o.Org.OrgId, Names[i], $"{prefixes[i]}.sortprobe.{Ux.Short()}@{o.Org.Code}.test", BaselineRoles.Technician);
        }

        const string q = "/api/v1/users?search=Sortprobe&pageSize=50";
        Assert.Equal(Names, await UxB.ColumnAsync(admin, q + "&sort=name&dir=asc", "fullName"));
        Assert.Equal(Enumerable.Reverse(Names), await UxB.ColumnAsync(admin, q + "&sort=name&dir=desc", "fullName"));
        Assert.Equal(Enumerable.Reverse(Names), await UxB.ColumnAsync(admin, q + "&sort=email&dir=asc", "fullName"));
        Assert.Equal(Names, await UxB.ColumnAsync(admin, q + "&sort=email&dir=desc", "fullName"));
        Assert.Equal(Names, await UxB.ColumnAsync(admin, q, "fullName")); // Run 1 default

        foreach (var bad in new[] { "sort=bogus&dir=asc", "sort=password_hash&dir=asc", "sort=email&dir=up" })
        {
            await Ux.ProblemAsync(await admin.GetAsync(q + "&" + bad), HttpStatusCode.UnprocessableEntity);
        }
    }

    // ---------------------------------------------------------------- imports

    [Fact] // contract E: GET /imports?sort=fileName&dir=asc|desc; absent sort keeps newest first (Run 1); unknown sort 422
    public async Task Imports_GivenSortAndDir_WhenListing_ThenOrderedAndDefaultUnchanged()
    {
        var d = await UxB.DraftOrgAsync(fx, "ux1b-sort-imports");
        // uploaded in the order c, a, b: newest first is b, a, c
        foreach (var (file, prefix) in new[] { ("c-sortprobe.csv", "SPC"), ("a-sortprobe.csv", "SPA"), ("b-sortprobe.csv", "SPB") })
        {
            await StageAsync(d.Owner, "assets", AssetsCsv(prefix, d.ClassName, d.Location, 1), file);
        }

        const string q = "/api/v1/imports?kind=assets&pageSize=50";
        Assert.Equal(["a-sortprobe.csv", "b-sortprobe.csv", "c-sortprobe.csv"], await UxB.ColumnAsync(d.Owner, q + "&sort=fileName&dir=asc", "fileName"));
        Assert.Equal(["c-sortprobe.csv", "b-sortprobe.csv", "a-sortprobe.csv"], await UxB.ColumnAsync(d.Owner, q + "&sort=fileName&dir=desc", "fileName"));
        Assert.Equal(["b-sortprobe.csv", "a-sortprobe.csv", "c-sortprobe.csv"], await UxB.ColumnAsync(d.Owner, q, "fileName"));

        foreach (var bad in new[] { "sort=bogus&dir=asc", "sort=created_by&dir=asc", "sort=fileName&dir=sideways" })
        {
            await Ux.ProblemAsync(await d.Owner.GetAsync(q + "&" + bad), HttpStatusCode.UnprocessableEntity);
        }
    }

    [Fact] // contract E: sorting never widens visibility - the sorted imports list of another administrator still hides the owner's drafts
    public async Task Imports_GivenSortedList_WhenAnotherAdministratorLists_ThenOwnersDraftsStillHidden()
    {
        var d = await UxB.DraftOrgAsync(fx, "ux1b-sort-vis");
        var draft = await UxB.StageDraftAsync(d, "SVD", "a-hidden-sortprobe.csv");
        foreach (var dir in new[] { "asc", "desc" })
        {
            var items = (await R2.OkJsonAsync(await d.Admin2.GetAsync($"/api/v1/imports?pageSize=200&sort=fileName&dir={dir}")))["items"]!.AsArray();
            Assert.Null(UxB.ImportItem(items, draft));
        }

        Assert.NotNull(UxB.ImportItem((await R2.OkJsonAsync(await d.Owner.GetAsync("/api/v1/imports?pageSize=200&sort=fileName&dir=asc")))["items"]!.AsArray(), draft));
    }
}
