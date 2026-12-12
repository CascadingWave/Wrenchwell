using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace Wrenchwell.Api.Infrastructure;

/// <summary>
/// R6c PLT-19, extended in Run 18 R3 (F1997, RS identity/address allow-lists): the client address comes from X-Forwarded-For only when the
/// request arrives from a trusted proxy. Web:TrustedProxies is a comma-separated list of IP addresses or CIDR networks (cloud load balancers
/// and the web proxy sit in a subnet, not at one address); Web:ForwardLimit (1 to 5, default 1 = the compose installation's single proxy)
/// is how many proxy hops are read from the right of the header. An invalid entry stops start-up naming the setting, never echoing it.
/// The framework's default loopback entries are cleared: only what is configured is trusted.
/// </summary>
public static class ForwardedClientAddress
{
    public const int DefaultForwardLimit = 1;
    public const int MaxForwardLimit = 5;

    /// <summary>The setting problems (names only) of Web:TrustedProxies and Web:ForwardLimit; empty when valid or unset.</summary>
    public static List<string> Problems(IConfiguration cfg)
    {
        var problems = new List<string>();
        if (cfg["Web:TrustedProxies"] is { Length: > 0 } trusted && !TryParse(trusted, out _, out _))
        {
            problems.Add("Web:TrustedProxies (WW_Web__TrustedProxies: IP addresses or CIDR networks, comma separated)");
        }

        if (cfg["Web:ForwardLimit"] is { Length: > 0 } limit && !(int.TryParse(limit, out var n) && n is >= 1 and <= MaxForwardLimit))
        {
            problems.Add($"Web:ForwardLimit (WW_Web__ForwardLimit: a whole number from 1 to {MaxForwardLimit})");
        }

        return problems;
    }

    /// <summary>The forwarded-headers options for a valid configuration, or null when no proxy is trusted.</summary>
    public static ForwardedHeadersOptions? Options(IConfiguration cfg)
    {
        if (cfg["Web:TrustedProxies"] is not { Length: > 0 } trusted || !TryParse(trusted, out var proxies, out var networks)) return null;
        var fwd = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor,
            ForwardLimit = cfg["Web:ForwardLimit"] is { Length: > 0 } l && int.TryParse(l, out var n) ? n : DefaultForwardLimit,
        };
        fwd.KnownProxies.Clear();
        fwd.KnownIPNetworks.Clear();
        foreach (var p in proxies) fwd.KnownProxies.Add(p);
        foreach (var net in networks) fwd.KnownIPNetworks.Add(net);
        return fwd;
    }

    private static bool TryParse(string value, out List<IPAddress> proxies, out List<System.Net.IPNetwork> networks)
    {
        proxies = [];
        networks = [];
        foreach (var entry in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (entry.Contains('/', StringComparison.Ordinal))
            {
                if (!System.Net.IPNetwork.TryParse(entry, out var net)) return false;
                networks.Add(net);
            }
            else if (IPAddress.TryParse(entry, out var ip))
            {
                proxies.Add(ip);
            }
            else
            {
                return false;
            }
        }

        return proxies.Count + networks.Count > 0;
    }
}
