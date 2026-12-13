namespace Wrenchwell.Api.Infrastructure;

/// <summary>Makes text that came from a request safe to write on one log line: line breaks and other control characters are replaced (CodeQL cs/log-forging).</summary>
internal static class LogText
{
    public static string Clean(string? value)
    {
        if (string.IsNullOrEmpty(value)) return value ?? "";
        var chars = value.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
            if (char.IsControl(chars[i])) chars[i] = '_';
        return new string(chars);
    }
}