using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wrenchwell.Api.Infrastructure;

/// <summary>
/// Run 9 R5 (PEN-31-AC8, PEN-31 SME note "omit cost fields from responses, not only the screen"; fork K673): a response body without its cost,
/// rate, value and total fields, for a caller who holds no work order access at the record's site (the Operator and Driver). Keys are matched
/// by name at every depth (cost, rate, total, amount and the money values of an asset) and removed, so the body never carries them.
/// Run 9 Gate 4 review R2-1: a key is matched by its WORDS (camelCase, PascalCase or snake_case), never by a substring, so a word that merely
/// ends in "rate" or "total" (generate, separate, corporate, subtotalled) survives, and the pagination counts (totalCount, totalPages,
/// totalItems, totalResults) are never money. The word rule only narrows the earlier pattern (a key it strips the earlier pattern stripped too).
/// </summary>
public static partial class CostFields
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> MoneyValues = new(StringComparer.OrdinalIgnoreCase) { "replacementValue", "disposalValue" };
    private static readonly HashSet<string> NotMoney = new(StringComparer.OrdinalIgnoreCase) { "totalCount", "totalPages", "totalItems", "totalResults" };

    /// <summary>
    /// The words of a key: split at '_' and '-', before an upper-case letter that follows a lower-case letter or a digit, and before the last
    /// capital of an acronym run ("unitPOCost" = unit, po, cost).
    /// </summary>
    [GeneratedRegex("[_-]+|(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")]
    private static partial Regex WordBreak();

    public static JsonNode? Omit<T>(T value)
    {
        var node = JsonSerializer.SerializeToNode(value, Web);
        Strip(node);
        return node;
    }

    /// <summary>
    /// A money key: an asset money value; or a key with the word cost(s) anywhere; the whole key rate(s); a key whose last word is rate, total or
    /// amount; a key whose first word is total(s) or amount(s); never a pagination count.
    /// </summary>
    public static bool IsMoneyKey(string key)
    {
        if (MoneyValues.Contains(key)) return true;
        if (NotMoney.Contains(key)) return false;
        var words = WordBreak().Split(key).Where(w => w.Length > 0).Select(w => w.ToLowerInvariant()).ToList();
        if (words.Count == 0) return false;
        var first = words[0];
        var last = words[^1];
        if (words.Any(w => w is "cost" or "costs")) return true;
        if (words.Count == 1) return first is "rate" or "rates" or "total" or "totals" or "amount" or "amounts";
        return last is "rate" or "total" or "amount" || first is "total" or "totals" or "amount" or "amounts";
    }

    private static void Strip(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var key in o.Select(kv => kv.Key).ToList())
                {
                    if (IsMoneyKey(key)) o.Remove(key);
                    else Strip(o[key]);
                }

                break;
            case JsonArray a:
                foreach (var item in a) Strip(item);
                break;
        }
    }
}
