using System;

namespace PfSearch.Core.Ui;

/// <summary>The pfsear.ch website pages the plugin opens in the browser.</summary>
public static class WebsiteLinks
{
    /// <summary>The website's base URL, without a trailing slash: the Website URL setting, or the API URL when that's empty.</summary>
    public static string Base(string? websiteUrl, string? apiUrl)
        => (string.IsNullOrWhiteSpace(websiteUrl) ? apiUrl ?? "" : websiteUrl).Trim().TrimEnd('/');

    /// <summary>The Settings page's plugin tokens section, where a member creates their token.</summary>
    public static string PluginTokens(string websiteBase) => websiteBase.Trim().TrimEnd('/') + "/me/settings#plugin";

    /// <summary>Where the player allows the plugin to act as them, for the browser to come back to <paramref name="port"/> on this computer.</summary>
    public static string Connect(string websiteBase, int port, string state, string challenge)
        => $"{websiteBase.Trim().TrimEnd('/')}/plugin/connect?port={port}&state={state}&challenge={challenge}";

    /// <summary>My parties, where saved parties are made and shared.</summary>
    public static string Parties(string websiteBase) => websiteBase.Trim().TrimEnd('/') + "/me/parties";

    /// <summary>A recruitment's own page.</summary>
    public static string Recruitment(string websiteBase, Guid id) => websiteBase.Trim().TrimEnd('/') + "/recruitments/" + id;
}
