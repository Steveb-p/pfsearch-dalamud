using System;

namespace Tenebris.Core.Api;

public enum TenebrisServer
{
    /// <summary>https://pfsear.ch</summary>
    Production,

    /// <summary>https://test.pfsear.ch</summary>
    Test,
}

/// <summary>The tenebris servers the plugin knows, and the debug override that replaces them.</summary>
public static class TenebrisServers
{
    public const string ProductionUrl = "https://pfsear.ch";
    public const string TestUrl = "https://test.pfsear.ch";

    public static string Url(TenebrisServer server) => server == TenebrisServer.Test ? TestUrl : ProductionUrl;

    /// <summary>The host shown for a server, e.g. <c>pfsear.ch</c>.</summary>
    public static string Name(TenebrisServer server) => new Uri(Url(server)).Host;

    /// <summary>The API URL: the override when one is set, otherwise the server's.</summary>
    public static string ApiUrl(TenebrisServer server, string? overrideUrl)
        => string.IsNullOrWhiteSpace(overrideUrl) ? Url(server) : overrideUrl.Trim();

    /// <summary>The server a URL is, ignoring case and a trailing slash; null for any other URL.</summary>
    public static TenebrisServer? Match(string? url)
    {
        var text = (url ?? "").Trim().TrimEnd('/');
        foreach (var server in Enum.GetValues<TenebrisServer>())
        {
            if (string.Equals(text, Url(server), StringComparison.OrdinalIgnoreCase))
            {
                return server;
            }
        }

        return null;
    }
}
