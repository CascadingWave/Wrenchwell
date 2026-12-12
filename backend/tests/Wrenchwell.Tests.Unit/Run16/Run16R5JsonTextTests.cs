using System.Reflection;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Reporting;

namespace Wrenchwell.Tests.Unit.Run16;

/// <summary>
/// Run 16 R5, FX16-38 (F1725 second half; ruling CR2-5 "malformed content is null, never an exception"; grounding correction SA-R16-24: the cast
/// class is wider than four sites, and the exception today is InvalidOperationException, not InvalidCastException). QA contract (the Developer
/// builds to it): a public static class JsonText in Wrenchwell.Data (namespace Wrenchwell.Data) with
///     public static string? StringOrNull(JsonNode? node)                 // a JSON string value, else null (number, bool, object, array, null)
///     public static string? StringOrNull(JsonNode? parent, string key)   // parent is a JsonObject and parent[key] a JSON string, else null
/// The second overload is the object-safe indexer: indexing a JsonValue or a JsonArray by a key never throws (CloseoutService.cs:130,164 index
/// release_verification, which may be a string in malformed content). Found BY NAME in the Wrenchwell.Data assembly so this project compiles before
/// the round exists. Red first: every JsonText case fails until the type exists; the PackSourceReports cases fail today with
/// InvalidOperationException (TextsOf :78-79 and the same code cast in VersionOf, the same defect class).
/// </summary>
public sealed class Run16R5JsonTextTests
{
    private static readonly Lazy<Type?> Helper = new(() =>
        typeof(Wrenchwell.Data.CalibrationProfileReads).Assembly.GetTypes().FirstOrDefault(t => t.Name == "JsonText" && t.IsAbstract && t.IsSealed));

    private static MethodInfo One()
    {
        Assert.True(Helper.Value is not null, "FX16-38: public static class JsonText in Wrenchwell.Data (namespace Wrenchwell.Data)");
        var m = Helper.Value!.GetMethod("StringOrNull", BindingFlags.Public | BindingFlags.Static, [typeof(JsonNode)]);
        Assert.True(m is not null && m.ReturnType == typeof(string), "JsonText.StringOrNull(JsonNode?) returning string?");
        return m!;
    }

    private static MethodInfo Two()
    {
        Assert.True(Helper.Value is not null, "FX16-38: public static class JsonText in Wrenchwell.Data (namespace Wrenchwell.Data)");
        var m = Helper.Value!.GetMethod("StringOrNull", BindingFlags.Public | BindingFlags.Static, [typeof(JsonNode), typeof(string)]);
        Assert.True(m is not null && m.ReturnType == typeof(string), "JsonText.StringOrNull(JsonNode? parent, string key) returning string? (the object-safe indexer)");
        return m!;
    }

    private static string? Read(JsonNode? n) => (string?)One().Invoke(null, [n]);

    private static string? Read(JsonNode? parent, string key) => (string?)Two().Invoke(null, [parent, key]);

    [Fact] // FX16-38-AC2 (valid content unchanged): a JSON string reads as itself, whitespace kept (callers trim as today)
    public void FX16_38_GivenString_WhenRead_ThenValue()
    {
        Assert.Equal("food.clean_release", Read(JsonValue.Create("food.clean_release")));
        Assert.Equal(" x ", Read(JsonNode.Parse("\" x \"")));
        Assert.Equal(string.Empty, Read(JsonNode.Parse("\"\"")));
    }

    [Theory] // FX16-38-AC1: a number, a bool, an object, an array or JSON null where a string is expected reads as not set, never an exception
    [InlineData("7")]
    [InlineData("5.5")]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("{\"code\":\"food.clean_release\"}")]
    [InlineData("[\"food.clean_release\"]")]
    [InlineData("null")]
    public void FX16_38_GivenNonString_WhenRead_ThenNull(string json)
    {
        var node = JsonNode.Parse(json);
        var ex = Record.Exception(() => Read(node));
        Assert.True(ex is null, $"{json} reads as not set, never {ex?.GetBaseException().GetType().Name}: {ex?.GetBaseException().Message}");
        Assert.Null(Read(node));
    }

    [Fact] // FX16-38-AC1: a C# null node is not set
    public void FX16_38_GivenNullNode_WhenRead_ThenNull() => Assert.Null(Read(null));

    [Fact] // FX16-38 (object-safe indexer, SA-R16-24): a key of an object reads its string; a missing key, a non-string member, and a parent that is a string, a number or an array (indexing a non-object) read as not set
    public void FX16_38_GivenParents_WhenIndexed_ThenObjectSafe()
    {
        var ok = JsonNode.Parse("""{"setting_key":"food.release_verification_required","self_certify_notice":5}""");
        Assert.Equal("food.release_verification_required", Read(ok, "setting_key"));
        Assert.Null(Read(ok, "self_certify_notice"));
        Assert.Null(Read(ok, "absent"));
        foreach (var parent in new[] { "\"on\"", "7", "true", "[1,2]", "null" })
        {
            var node = JsonNode.Parse(parent);
            var ex = Record.Exception(() => Read(node, "setting_key"));
            Assert.True(ex is null, $"indexing {parent} by a key is not set, never {ex?.GetBaseException().GetType().Name}: {ex?.GetBaseException().Message}");
            Assert.Null(Read(node, "setting_key"));
        }

        Assert.Null(Read(null, "setting_key"));
    }

    // ------------------------------------------------------------------------- PackSourceReports.TextsOf / VersionOf (:78-79, :89)

    private static DeclaredReport Report(string code, string definitionsJson) =>
        new(code, "QA report", "pack_food_release_skips", "food", "{\"report_definitions\":" + definitionsJson + "}", null);

    [Fact] // FX16-38 (SA-R16-24, PackSourceReports.TextsOf :78): a sibling definition whose code is a number is skipped (today InvalidOperationException); the real definition's texts are read
    public void FX16_38_GivenNumericSiblingCode_WhenTextsOf_ThenSkippedAndTextsRead()
    {
        var d = Report("food.skipped_release_steps", """[{"code":7,"formula_text":"x"},{"code":"food.skipped_release_steps","formula_text":"Counts skipped steps","rules_text":"One row per step"}]""");
        var ex = Record.Exception(() => PackSourceReports.TextsOf(d));
        Assert.True(ex is null, $"a numeric sibling code never throws: {ex?.GetType().Name} {ex?.Message}");
        Assert.Equal<(string?, string?)>(("Counts skipped steps", "One row per step"), PackSourceReports.TextsOf(d));
    }

    [Fact] // FX16-38 (SA-R16-24, TextsOf :79): formula_text or rules_text that is not a string (number, object, array) reads as not stated (null), never an exception
    public void FX16_38_GivenNonStringTexts_WhenTextsOf_ThenNull()
    {
        var d = Report("food.facility_repairs", """[{"code":"food.facility_repairs","formula_text":{"text":"x"},"rules_text":12}]""");
        var ex = Record.Exception(() => PackSourceReports.TextsOf(d));
        Assert.True(ex is null, $"non-string texts never throw: {ex?.GetType().Name} {ex?.Message}");
        Assert.Equal<(string?, string?)>((null, null), PackSourceReports.TextsOf(d));
        var arr = Report("food.facility_repairs", """[{"code":"food.facility_repairs","formula_text":["a"],"rules_text":"Kept"}]""");
        Assert.Equal<(string?, string?)>((null, "Kept"), PackSourceReports.TextsOf(arr));
    }

    [Fact] // FX16-38 (same defect class, VersionOf :89 uses the same (string?)r["code"] cast): a numeric sibling code is skipped; the version is read
    public void FX16_38_GivenNumericSiblingCode_WhenVersionOf_ThenSkippedAndVersionRead()
    {
        var d = Report("food.instruments_no_schedule", """[{"code":{"x":1}},{"code":"food.instruments_no_schedule","definition_version":"1"}]""");
        var ex = Record.Exception(() => PackSourceReports.VersionOf(d));
        Assert.True(ex is null, $"an object sibling code never throws: {ex?.GetType().Name} {ex?.Message}");
        Assert.Equal("1", PackSourceReports.VersionOf(d));
    }

    [Fact] // FX16-38-AC2 (valid content unchanged, pin): well-formed definitions read exactly as before (texts, version text, version number as text)
    public void FX16_38_GivenValidDefinitions_WhenRead_ThenUnchanged()
    {
        var d = Report("a.b", """[{"code":"a.b","formula_text":"F","rules_text":"R","definition_version":"2"}]""");
        Assert.Equal<(string?, string?)>(("F", "R"), PackSourceReports.TextsOf(d));
        Assert.Equal("2", PackSourceReports.VersionOf(d));
        Assert.Equal("3", PackSourceReports.VersionOf(Report("a.b", """[{"code":"a.b","definition_version":3}]""")));
        Assert.Equal<(string?, string?)>((null, null), PackSourceReports.TextsOf(Report("a.c", """[{"code":"a.b","formula_text":"F"}]""")));
    }
}
