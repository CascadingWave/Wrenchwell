// Run 3 R2b (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R2B (or removes the guard).
// Expected contract types (contract F33 and API "Submit bodies gain categoryId + customValues (validated against the version:
// required, type, options; 422 category_field_required / category_retired)"; namespace Wrenchwell.Modules.Work; pure):
//   public sealed record CategoryFieldDef(string Key, string Label, string Type, bool Required, IReadOnlyList<string>? Options, bool VisibleToAnonymous);
//   public sealed record CategoryCheck(string? Code, IReadOnlyDictionary<string, string> Errors) { public bool Ok => Code is null; }
//   public static class CategoryFormValidator
//   {
//       public const string FieldRequired = "category_field_required";
//       public const string Retired = "category_retired";
//       public const string FieldInvalid = "category_field_invalid";
//       public static readonly string[] Types = ["text", "number", "date", "pick", "checkbox", "yesno"];
//       // values: the submitted customValues object keyed by field key (null = none given). anonymous: the public form.
//       public static CategoryCheck Validate(bool categoryActive, IReadOnlyList<CategoryFieldDef> fields, JsonObject? values, bool anonymous);
//   }
// Value forms (QA assumption): text and pick are JSON strings; number a JSON number; date "yyyy-MM-dd"; checkbox and yesno
// true/false (false is an answer: a required yes/no answered "No" is valid). Empty or whitespace text counts as missing.
// Code precedence: category_retired, then category_field_required, then category_field_invalid. Errors are keyed by field key.
// Anonymous (WRQ-11-AC3): fields not visibleToAnonymous are neither required nor accepted (a value for one is an error);
// a key that is not a field of the version is an error.
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Work;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>Run 3 R2b category form validation (WRQ-11 AC1, AC2, AC3; contract F33).</summary>
public sealed class CategoryFormValidatorTests
{
    private static CategoryFieldDef F(string key, string type, bool required = false, string[]? options = null, bool anon = false) =>
        new(key, key.Replace('_', ' '), type, required, options, anon);

    private static readonly CategoryFieldDef Water = F("water_on_floor", "yesno", required: true, anon: true);

    private static JsonObject V(params (string Key, JsonNode? Value)[] values)
    {
        var o = new JsonObject();
        foreach (var (k, v) in values) o[k] = v;
        return o;
    }

    [Fact] // WRQ-11-AC1: required field "Is water on the floor?" not answered -> category_field_required with the field's key
    public void WRQ11_AC1_GivenRequiredField_WhenNotAnswered_ThenFieldRequired()
    {
        var r = CategoryFormValidator.Validate(true, [Water], V(), anonymous: false);
        Assert.False(r.Ok);
        Assert.Equal(CategoryFormValidator.FieldRequired, r.Code);
        Assert.True(r.Errors.ContainsKey("water_on_floor"));

        var none = CategoryFormValidator.Validate(true, [Water], null, anonymous: false);
        Assert.Equal(CategoryFormValidator.FieldRequired, none.Code);
    }

    [Theory] // WRQ-11-AC1: answering lets it save ("No" is an answer)
    [InlineData(true)]
    [InlineData(false)]
    public void WRQ11_AC1_GivenRequiredYesNo_WhenAnswered_ThenOk(bool answer)
    {
        var r = CategoryFormValidator.Validate(true, [Water], V(("water_on_floor", answer)), anonymous: false);
        Assert.True(r.Ok, string.Join("; ", r.Errors.Select(e => $"{e.Key}: {e.Value}")));
        Assert.Empty(r.Errors);
    }

    [Theory] // checklist floor: a required text field empty or whitespace-only counts as missing
    [InlineData("")]
    [InlineData("   ")]
    public void WRQ11_GivenRequiredText_WhenBlank_ThenFieldRequired(string text)
    {
        var r = CategoryFormValidator.Validate(true, [F("panel", "text", required: true)], V(("panel", text)), anonymous: false);
        Assert.Equal(CategoryFormValidator.FieldRequired, r.Code);
    }

    [Fact] // optional fields may be left out
    public void WRQ11_GivenOptionalFields_WhenOmitted_ThenOk()
    {
        var r = CategoryFormValidator.Validate(true, [F("panel", "text"), F("count", "number"), F("seen", "date")], V(), anonymous: false);
        Assert.True(r.Ok);
    }

    [Theory] // F33 types: a value of the wrong type is refused on that field (number, date, checkbox, yesno)
    [InlineData("number", "\"twelve\"")]
    [InlineData("number", "true")]
    [InlineData("date", "\"31/12/2026\"")]
    [InlineData("date", "\"2026-02-30\"")]
    [InlineData("date", "12")]
    [InlineData("checkbox", "\"yes\"")]
    [InlineData("yesno", "\"maybe\"")]
    [InlineData("text", "42")]
    public void WRQ11_GivenWrongType_WhenValidated_ThenFieldError(string type, string json)
    {
        var r = CategoryFormValidator.Validate(true, [F("f1", type)], V(("f1", JsonNode.Parse(json))), anonymous: false);
        Assert.False(r.Ok);
        Assert.True(r.Errors.ContainsKey("f1"), $"{type} {json}");
    }

    [Theory] // F33 types: well-formed values pass (number zero, negative and decimal; leap day; checkbox)
    [InlineData("number", "0")]
    [InlineData("number", "-3.5")]
    [InlineData("date", "\"2028-02-29\"")]
    [InlineData("checkbox", "true")]
    [InlineData("text", "\"Panel B-12\"")]
    public void WRQ11_GivenRightType_WhenValidated_ThenOk(string type, string json)
    {
        var r = CategoryFormValidator.Validate(true, [F("f1", type)], V(("f1", JsonNode.Parse(json))), anonymous: false);
        Assert.True(r.Ok, string.Join("; ", r.Errors.Select(e => $"{e.Key}: {e.Value}")));
    }

    [Fact] // F33 options: a pick value must be one of the options (exact)
    public void WRQ11_GivenPickField_WhenValueNotAnOption_ThenFieldError()
    {
        var pick = F("floor", "pick", options: ["Ground", "First"]);
        Assert.True(CategoryFormValidator.Validate(true, [pick], V(("floor", "First")), anonymous: false).Ok);
        var bad = CategoryFormValidator.Validate(true, [pick], V(("floor", "Basement")), anonymous: false);
        Assert.False(bad.Ok);
        Assert.True(bad.Errors.ContainsKey("floor"));
    }

    [Fact] // WRQ-11-AC2: a retired category cannot be chosen for a new request (category_retired before any field check)
    public void WRQ11_AC2_GivenRetiredCategory_WhenValidated_ThenRetired()
    {
        var r = CategoryFormValidator.Validate(false, [Water], V(("water_on_floor", true)), anonymous: false);
        Assert.Equal(CategoryFormValidator.Retired, r.Code);
        var missing = CategoryFormValidator.Validate(false, [Water], V(), anonymous: false);
        Assert.Equal(CategoryFormValidator.Retired, missing.Code);
    }

    [Fact] // a key that is not a field of the version is refused (nothing unknown is stored in custom_values)
    public void WRQ11_GivenUnknownKey_WhenValidated_ThenFieldError()
    {
        var r = CategoryFormValidator.Validate(true, [F("panel", "text")], V(("panel", "B"), ("extra", "x")), anonymous: false);
        Assert.False(r.Ok);
        Assert.True(r.Errors.ContainsKey("extra"));
    }

    [Fact] // WRQ-11-AC3: on the public form a staff-only field is not required (the visitor never sees it) and a value for it is refused
    public void WRQ11_AC3_GivenStaffOnlyRequiredField_WhenAnonymous_ThenNotRequiredAndNotAccepted()
    {
        var staffOnly = F("panel", "text", required: true, anon: false);
        var ok = CategoryFormValidator.Validate(true, [Water, staffOnly], V(("water_on_floor", false)), anonymous: true);
        Assert.True(ok.Ok, string.Join("; ", ok.Errors.Select(e => $"{e.Key}: {e.Value}")));

        var smuggled = CategoryFormValidator.Validate(true, [Water, staffOnly], V(("water_on_floor", true), ("panel", "B-12")), anonymous: true);
        Assert.False(smuggled.Ok);
        Assert.True(smuggled.Errors.ContainsKey("panel"));

        // signed-in staff: the same field is required
        var staff = CategoryFormValidator.Validate(true, [Water, staffOnly], V(("water_on_floor", true)), anonymous: false);
        Assert.Equal(CategoryFormValidator.FieldRequired, staff.Code);
    }

    [Fact] // F33: the six field types of the contract
    public void WRQ11_GivenTypes_WhenRead_ThenTheSixContractTypes()
    {
        foreach (var t in new[] { "text", "number", "date", "pick", "checkbox", "yesno" }) Assert.Contains(t, CategoryFormValidator.Types);
        Assert.Equal(6, CategoryFormValidator.Types.Length);
    }
}
