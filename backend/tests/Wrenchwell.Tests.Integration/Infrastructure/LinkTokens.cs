using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Integration.Infrastructure;

/// <summary>
/// Run 2 C-16: one-time links moved their token out of the URL path into the fragment
/// (/invitation#&lt;orgIdN&gt;.&lt;token&gt;, /password-reset#&lt;orgIdN&gt;.&lt;token&gt;, /operator/sign-in#setup=&lt;token&gt;).
/// Existing tests read the token from a link through this helper, which accepts both the new fragment form and the
/// older path / query form, so their assertions stay otherwise identical.
/// </summary>
public static partial class LinkTokens
{
    /// <summary>The token carried by a one-time link (fragment form first, then ?setup=, then the last path segment).</summary>
    public static string Of(string link)
    {
        var hash = link.IndexOf('#', StringComparison.Ordinal);
        if (hash >= 0)
        {
            var fragment = link[(hash + 1)..];
            return fragment.StartsWith("setup=", StringComparison.Ordinal) ? fragment["setup=".Length..] : fragment;
        }

        var q = link.IndexOf("?setup=", StringComparison.Ordinal);
        if (q >= 0) return link[(q + "?setup=".Length)..];
        return link.TrimEnd('/').Split('/').Last();
    }

    /// <summary>A password-reset link inside a message, either form; group 1 is the token.</summary>
    [GeneratedRegex(@"/password-reset[/#]([0-9a-f]{32}\.[A-Za-z0-9_\-]+)")]
    public static partial Regex ResetLink();

    /// <summary>True when the text holds a password-reset link of either form.</summary>
    public static bool HasResetLink(string text) =>
        text.Contains("/password-reset/", StringComparison.Ordinal) || text.Contains("/password-reset#", StringComparison.Ordinal);

    /// <summary>True when the text holds an invitation link of either form.</summary>
    public static bool HasInvitationLink(string text) =>
        text.Contains("/invitation/", StringComparison.Ordinal) || text.Contains("/invitation#", StringComparison.Ordinal);
}
