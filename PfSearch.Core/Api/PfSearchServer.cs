using System;

namespace PfSearch.Core.Api;

/// <summary>The server the plugin talks to, and the debug override that replaces it.</summary>
public static class PfSearchServer
{
    public const string Url = "https://pfsear.ch";

    /// <summary>The host shown for it.</summary>
    public const string Name = "pfsear.ch";

    /// <summary>The API URL: the override when one is set, otherwise pfsear.ch's.</summary>
    public static string ApiUrl(string? overrideUrl)
        => string.IsNullOrWhiteSpace(overrideUrl) ? Url : overrideUrl.Trim();

    /// <summary>Whether a URL is pfsear.ch's, ignoring case and a trailing slash.</summary>
    public static bool IsUrl(string? url)
        => string.Equals((url ?? "").Trim().TrimEnd('/'), Url, StringComparison.OrdinalIgnoreCase);
}
