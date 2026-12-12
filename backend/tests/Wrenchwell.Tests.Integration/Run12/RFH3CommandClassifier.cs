namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 15 K (FX15-13): the RFH3 decision counter's classifier, pulled out of <see cref="RFH3CloseoutGateOnceTests"/> so a unit test pins it
/// (the file is linked into Wrenchwell.Tests.Unit). A command naming the flag TABLE app.asset_pack_flag is the gate's decision
/// (BlockingTypesAsync) unless it also names the definition TABLE platform.pack_flag_definition (ClassConfigFallback.BlockAsync, the HCF-50
/// fallback read). The decision's own text names the COLUMN asset_pack_flag.pack_flag_definition_id, which the schema-qualified table name
/// never matches. The text is matched with its double quotes removed, so quoted and unquoted identifiers classify the same.
/// </summary>
public static class RFH3CommandClassifier
{
    public const string FlagTable = "asset_pack_flag";
    public const string DefinitionTable = "platform.pack_flag_definition";

    public enum Kind
    {
        Other,
        Decision,
        FallbackRead,
    }

    public static Kind Classify(string? commandText)
    {
        // FX15-13: identifiers may be quoted ("app"."asset_pack_flag"); every double quote is removed before matching
        var text = (commandText ?? string.Empty).Replace("\"", string.Empty, StringComparison.Ordinal);
        if (!text.Contains(FlagTable, StringComparison.OrdinalIgnoreCase)) return Kind.Other;
        return text.Contains(DefinitionTable, StringComparison.OrdinalIgnoreCase) ? Kind.FallbackRead : Kind.Decision;
    }
}
