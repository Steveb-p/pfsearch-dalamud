using System;

namespace Tenebris.Core.Ui;

/// <summary>The tenebris website pages the plugin opens in the browser.</summary>
public static class WebsiteLinks
{
    /// <summary>The website's base URL, without a trailing slash: the Website URL setting, or the API URL when that's empty.</summary>
    public static string Base(string? websiteUrl, string? apiUrl)
        => (string.IsNullOrWhiteSpace(websiteUrl) ? apiUrl ?? "" : websiteUrl).Trim().TrimEnd('/');

    /// <summary>The form that opens a new recruitment.</summary>
    public static string NewRecruitment(string websiteBase) => websiteBase.Trim().TrimEnd('/') + "/recruitments/new";

    /// <summary>The Settings page's plugin tokens section, where a member creates their token.</summary>
    public static string PluginTokens(string websiteBase) => websiteBase.Trim().TrimEnd('/') + "/me/settings#plugin";

    /// <summary>My parties, where saved parties are made and shared.</summary>
    public static string Parties(string websiteBase) => websiteBase.Trim().TrimEnd('/') + "/me/parties";

    /// <summary>The friend list, on one of its groups: where groups and notes are changed.</summary>
    public static string FriendGroup(string websiteBase, int groupId) => $"{websiteBase.Trim().TrimEnd('/')}/friend-list?group={groupId}";

    /// <summary>A recruitment's own page.</summary>
    public static string Recruitment(string websiteBase, Guid id) => websiteBase.Trim().TrimEnd('/') + "/recruitments/" + id;
}
