using System.Text;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// CO-R7-14 (CSE-21): requester-supplied text (the anonymous contact's name, a requester-visible comment, the question, a decline
/// reason) cleaned for the requester mail only; the stored text is never changed. <see cref="Line"/> is for one-line places (the
/// greeting, the recipient name, a reason): every control character becomes a space and whitespace runs collapse to one space.
/// <see cref="Block"/> is for multi-line text: CRLF and CR become LF, control characters other than LF and TAB are removed, and
/// runs of blank lines are capped at one.
/// </summary>
public static class ContactMailText
{
    /// <summary>The greeting name when the contact's name is empty after cleaning ("Hello there,").</summary>
    public const string NoName = "there";

    public static string Line(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var sb = new StringBuilder(text.Length);
        var space = false;
        foreach (var ch in text)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch))
            {
                space = sb.Length > 0;
                continue;
            }

            if (space) sb.Append(' ');
            space = false;
            sb.Append(ch);
        }

        return sb.ToString();
    }

    public static string Block(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var normalised = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var sb = new StringBuilder(normalised.Length);
        var newlines = 0;
        foreach (var ch in normalised)
        {
            if (ch == '\n')
            {
                if (++newlines <= 2) sb.Append(ch);
                continue;
            }

            if (char.IsControl(ch) && ch != '\t') continue;
            newlines = 0;
            sb.Append(ch);
        }

        return sb.ToString();
    }
}
