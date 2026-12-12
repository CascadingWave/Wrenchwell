using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Catalog;

namespace Wrenchwell.Tests.Unit;

/// <summary>AST-06 naming convention rules and AST-09 default-value typing, at the cheapest layer (no database).</summary>
public sealed class CatalogRulesTests
{
    private static readonly string[] Types = ["site", "building", "floor_or_area", "room"];

    [Theory] // AST-06 AC1: a convention is validated on save
    [InlineData("PMP-{site}-{nnn}")]
    [InlineData("AHU-{building}-{nn}")]
    [InlineData("{Floor_Or_Area}/{n}")]
    [InlineData("VEH-{nnnnnn}")]
    [InlineData("Plain text name")]
    [InlineData("{class} {manufacturer} {model} at {location}")]
    public void AST06_GivenValidPattern_WhenParsed_ThenNoError(string pattern)
    {
        var (tokens, error) = NamingPattern.Parse(pattern, Types);
        Assert.Null(error);
        Assert.NotEmpty(tokens!);
    }

    [Theory] // AST-06 negatives: unknown placeholder, unbalanced braces, empty and nested placeholders, a 7-digit sequence
    [InlineData("FAN-{colour}-{nn}", "Unknown placeholder {colour}")]
    [InlineData("FAN-{nn", "not closed")]
    [InlineData("FAN-nn}", "no opening brace")]
    [InlineData("FAN-{}", "empty")]
    [InlineData("FAN-{a{b}}", "nested")]
    [InlineData("FAN-{nnnnnnn}", "Unknown placeholder")]
    public void AST06_GivenInvalidPattern_WhenParsed_ThenNamedError(string pattern, string expected)
    {
        var (tokens, error) = NamingPattern.Parse(pattern, Types);
        Assert.Null(tokens);
        Assert.Contains(expected, error, StringComparison.Ordinal);
    }

    [Fact] // AST-06: the type key of a licensee node type name
    public void AST06_GivenTypeNames_WhenKeyed_ThenLowerUnderscore()
    {
        Assert.Equal("floor_or_area", NamingPattern.TypeKey(" Floor or Area "));
        Assert.Equal("building", NamingPattern.TypeKey("Building"));
        Assert.Equal("plant_room_2", NamingPattern.TypeKey("Plant-room #2"));
    }

    [Fact] // AST-06: suggestion fills known values and pads the sequence; the fit check is case-insensitive and a sequence must be digits; unknown values match any text
    public void AST06_GivenConvention_WhenSuggestingAndChecking_ThenFilledAndMatched()
    {
        var (tokens, _) = NamingPattern.Parse("PMP-{site}-{building}-{nnn}", Types);
        var values = new Dictionary<string, string> { ["site"] = "NG1" };
        Assert.Equal("PMP-NG1-{building}-007", NamingPattern.Suggest(tokens!, values, 7));
        Assert.Equal("PMP-NG1-{building}-###", NamingPattern.Suggest(tokens!, values, null));
        Assert.Equal("PMP-NG1-{building}-1234", NamingPattern.Suggest(tokens!, values, 1234));
        Assert.True(NamingPattern.Matches(tokens!, values, "pmp-ng1-BLDA-012"));
        Assert.True(NamingPattern.Matches(tokens!, values, " PMP-NG1-B-0001 "));
        Assert.False(NamingPattern.Matches(tokens!, values, "PMP-NG1-BLDA-12")); // two digits, three required
        Assert.False(NamingPattern.Matches(tokens!, values, "PMP-RD2-BLDA-012")); // another site
        Assert.False(NamingPattern.Matches(tokens!, values, "Feed pump 1"));
        Assert.False(NamingPattern.Matches(tokens!, values, "PMP-NG1--012")); // an unknown value still needs text
    }

    [Theory] // AST-09 default values are typed by the field's data kind (blank means no default)
    [InlineData("number", " 12.5 ", "12.5", null)]
    [InlineData("number", "a lot", null, "enter a number")]
    [InlineData("date", "2026-10-30", "\"2026-10-30\"", null)]
    [InlineData("date", "30/10/2026", null, "YYYY-MM-DD")]
    [InlineData("boolean", "Yes", "true", null)]
    [InlineData("boolean", "no", "false", null)]
    [InlineData("boolean", "maybe", null, "yes or no")]
    [InlineData("choice", "Packing", "\"Packing\"", null)]
    [InlineData("choice", "packing", null, "listed values")]
    [InlineData("text", "Example Pump Co", "\"Example Pump Co\"", null)]
    [InlineData("text", "   ", null, null)]
    public void AST09_GivenDefaultValue_WhenTyped_ThenJsonOrFieldError(string kind, string raw, string? json, string? error)
    {
        var field = new CustomFieldDefinition { Label = "Field", DataKind = kind, Choices = "[\"Mechanical\",\"Packing\"]" };
        var (j, e) = AssetClassService.ToJson(field, raw);
        Assert.Equal(json, j);
        if (error is null) Assert.Null(e);
        else Assert.Contains(error, e, StringComparison.Ordinal);
    }

    [Fact] // AST-09: a stored default is shown as plain text
    public void AST09_GivenStoredJson_WhenDisplayed_ThenPlainText()
    {
        Assert.Equal("Acme", AssetClassService.DisplayValue("\"Acme\""));
        Assert.Equal("yes", AssetClassService.DisplayValue("true"));
        Assert.Equal("12.5", AssetClassService.DisplayValue("12.5"));
        Assert.Null(AssetClassService.DisplayValue(null));
    }
}
