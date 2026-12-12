using System.Text.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Audit;

namespace Wrenchwell.Tests.Unit;

/// <summary>PLT-22 audit hash input: RFC 8785 canonical JSON (ordering, escaping, numbers).</summary>
public sealed class CanonicalJsonTests
{
    private static string Canon(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return CanonicalJson.Serialize(doc.RootElement);
    }

    [Fact] // members sorted by UTF-16 code units: U+1F600 (surrogate D83D) sorts BEFORE U+FB00, unlike code-point order
    public void PLT22_GivenMembersOutOfOrder_WhenCanonicalized_ThenSortedByUtf16CodeUnits()
    {
        var json = "{\"ﬀ\":6,\"😀\":5,\"€\":4,\"a\":3,\"Z\":2,\"10\":1,\"1\":0}";
        Assert.Equal("{\"1\":0,\"10\":1,\"Z\":2,\"a\":3,\"€\":4,\"😀\":5,\"ﬀ\":6}", Canon(json));
    }

    [Fact] // nested objects are sorted too; array order is kept; no whitespace
    public void PLT22_GivenNestedStructure_WhenCanonicalized_ThenNestedMembersSortedArraysKeptNoWhitespace()
    {
        Assert.Equal("{\"a\":[3,1,{\"x\":true,\"y\":null}],\"b\":{\"c\":false,\"d\":\"e\"}}",
            Canon("{ \"b\" : { \"d\" : \"e\", \"c\" : false }, \"a\" : [ 3, 1, { \"y\" : null, \"x\" : true } ] }"));
    }

    [Fact] // minimal escaping: quote, backslash, the short escapes, other controls as lower-case \u00xx; '/' and non-ASCII raw
    public void PLT22_GivenSpecialCharacters_WhenCanonicalized_ThenRfc8785Escaping()
    {
        var value = "q\"b\\s/\b\f\n\r\t\u0001\u001f<>&é€";
        var json = JsonSerializer.Serialize(new Dictionary<string, string> { ["k"] = value });
        Assert.Equal("{\"k\":\"q\\\"b\\\\s/\\b\\f\\n\\r\\t\\u0001\\u001f<>&é€\"}", Canon(json));
    }

    [Theory] // integers in plain form; integral doubles without exponent or fraction; fractions shortest round-trip
    [InlineData("0", "0")]
    [InlineData("-0", "0")]
    [InlineData("42", "42")]
    [InlineData("-7", "-7")]
    [InlineData("9007199254740991", "9007199254740991")]
    [InlineData("1.0", "1")]
    [InlineData("1e2", "100")]
    [InlineData("1.5", "1.5")]
    [InlineData("0.1", "0.1")]
    public void PLT22_GivenNumber_WhenCanonicalized_ThenCanonicalForm(string input, string expected) =>
        Assert.Equal($"[{expected}]", Canon($"[{input}]"));

    [Fact] // the dictionary overload used by the audit writer gives the same result as the element overload
    public void PLT22_GivenDictionaryMembers_WhenCanonicalized_ThenSameAsJsonElementForm()
    {
        var members = new Dictionary<string, object?>
        {
            ["seq"] = 12L,
            ["action"] = "user.invited",
            ["old_value"] = null,
            ["new_value"] = JsonNode.Parse("{\"b\":1,\"a\":\"<x>\"}"),
        };
        var viaDictionary = CanonicalJson.Serialize(members);
        Assert.Equal("{\"action\":\"user.invited\",\"new_value\":{\"a\":\"<x>\",\"b\":1},\"old_value\":null,\"seq\":12}", viaDictionary);
        Assert.Equal(viaDictionary, Canon(viaDictionary));
    }

    [Fact] // the same object written in two different orders canonicalizes identically (stable hash input)
    public void PLT22_GivenSameObjectDifferentOrder_WhenCanonicalized_ThenIdentical() =>
        Assert.Equal(Canon("{\"x\":1,\"y\":[1,2],\"z\":{\"b\":2,\"a\":1}}"), Canon("{\"z\":{\"a\":1,\"b\":2},\"y\":[1,2],\"x\":1}"));
}
