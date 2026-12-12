using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;

namespace Wrenchwell.Tests.Unit.Run7;

/// <summary>
/// Run 7 R2a, CO-R7-11-AC9 (CSE-R6-43; rulings register row CO-R7-11/CSE-R6-43), red first: the record packet CSV builds TYPED cells. The packet
/// writer is the private static RecordPacketService.Csv(IReadOnlyList&lt;JsonObject&gt;) returning the CSV bytes (Wrenchwell.Modules.Reporting,
/// reached through the Hosting reference); it is called by reflection BY NAME so this file compiles today. A JSON number is a decimal cell (exact,
/// never neutralised), true/false a bool cell, a string is neutralised then quoted as before, null is empty.
/// </summary>
public sealed class R2aPacketCsvTypedCellsTests
{
    private static byte[] PacketCsv(IReadOnlyList<JsonObject> rows)
    {
        var type = Assembly.Load("Wrenchwell.Modules.Reporting").GetType("Wrenchwell.Modules.Reporting.RecordPacketService", throwOnError: true)!;
        var csv = type.GetMethod("Csv", BindingFlags.NonPublic | BindingFlags.Static, [typeof(IReadOnlyList<JsonObject>)])
            ?? throw new Xunit.Sdk.XunitException("RecordPacketService.Csv(IReadOnlyList<JsonObject>) (static) is the packet CSV writer");
        return (byte[])csv.Invoke(null, [rows])!;
    }

    private static string[] Lines(byte[] bytes) =>
        new UTF8Encoding(false).GetString(bytes).TrimStart('﻿').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

    [Fact] // CO-R7-11-AC9: -12.50, a large integer and a boolean are written exactly (no leading quote); the text cells "=1+1" and "-note" carry the single leading quote; null is empty; the JSON row is not changed by the CSV build
    public void CO_R7_11_AC9_GivenPacketPartWithNumbersBoolsAndTriggerText_WhenCsvWritten_ThenNumbersExactAndTextNeutralised()
    {
        var row = (JsonObject)JsonNode.Parse("""
            {"credit":-12.50,"big":12345678901234567890123,"flag":true,"off":false,"formula":"=1+1","note":"-note","gone":null,"count":-3}
            """)!;
        var before = row.ToJsonString();

        var lines = Lines(PacketCsv([row]));

        Assert.Equal(2, lines.Length);
        Assert.Equal("credit,big,flag,off,formula,note,gone,count", lines[0]);
        var cells = lines[1].Split(',');
        Assert.Equal("-12.50", cells[0]); // main: '-12.50 (the number went through the text neutraliser)
        Assert.Equal("12345678901234567890123", cells[1]);
        Assert.Equal("true", cells[2]);
        Assert.Equal("false", cells[3]);
        Assert.Equal("'=1+1", cells[4]);
        Assert.Equal("'-note", cells[5]);
        Assert.Equal(string.Empty, cells[6]);
        Assert.Equal("-3", cells[7]); // main: '-3
        Assert.Equal(before, row.ToJsonString()); // the JSON entry beside the CSV is built from the same row, unchanged
    }

    [Fact] // CO-R7-11-AC9 sibling: an object or array value is still written as its JSON text (unchanged), a positive number is unchanged, text without a trigger is unchanged
    public void CO_R7_11_AC9_GivenObjectArrayAndPlainValues_WhenCsvWritten_ThenAsBefore()
    {
        var row = (JsonObject)JsonNode.Parse("""{"n":7,"plain":"Pump seal","list":[1],"obj":{"a":1}}""")!;
        var cells = Lines(PacketCsv([row]))[1];
        Assert.StartsWith("7,Pump seal,", cells, StringComparison.Ordinal);
        Assert.Contains("[1]", cells, StringComparison.Ordinal);
        Assert.Contains("\"{\"\"a\"\":1}\"", cells, StringComparison.Ordinal); // an object has a quote, so it is RFC 4180 quoted as today
    }
}
