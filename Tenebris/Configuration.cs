using System;
using Dalamud.Configuration;
using Tenebris.Core.Api;
using Tenebris.Core.Ui;

namespace Tenebris;

public enum ApplyMode
{
    /// <summary>Open your own listing, press Edit, change the slots, press Recruit Members. No gap without a listing.</summary>
    EditListing,

    /// <summary>End the listing (confirming the game's prompt), then post it again from the Party Finder window.</summary>
    EndThenRepost,
}

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public const int DefaultPollIntervalSeconds = 30;
    public const int MinimumPollIntervalSeconds = 15;
    public const int MaximumPollIntervalSeconds = 600;

    public const int CurrentVersion = 4;

    // 2: recruitments replaced runs; SelectedRunId is gone.
    // 3: the server is picked (Server); BaseUrl only overrides it, and one naming a server became that Server (Migrate).
    // 4: a WebsiteUrl naming a server, left over from typing the URLs in, is cleared: links follow the picked Server (Migrate).
    public int Version { get; set; } = CurrentVersion;

    /// <summary>Which tenebris server to use, unless <see cref="BaseUrl"/> overrides it.</summary>
    public TenebrisServer Server { get; set; } = TenebrisServer.Production;

    /// <summary>Debug override of <see cref="Server"/>'s URL, e.g. http://localhost:8124; empty uses the server's.</summary>
    public string BaseUrl { get; set; } = "";

    /// <summary>Personal plugin token from the tenebris Settings page. Stored in plain text in the plugin config file.</summary>
    public string Token { get; set; } = "";

    /// <summary>
    /// Debug override of where the leader's browser reaches tenebris, for every link the plugin opens; empty means the
    /// API URL. They can differ: the game (under Wine, say) may reach tenebris at http://localhost:8124 while the browser
    /// is signed in at https://tenebris-server.wip.
    /// </summary>
    public string WebsiteUrl { get; set; } = "";

    /// <summary>
    /// Check tenebris on its own, as changes happen, or every <see cref="PollIntervalSeconds"/> while it can't say when
    /// they do: new registrations notify, and each check keeps the recruitment open; not while logged out, or on another
    /// character than it's for. Off (the default), the plugin only checks when one of its windows opens, on Refresh, and
    /// after the leader's own actions.
    /// </summary>
    public bool BackgroundChecks { get; set; }

    public int PollIntervalSeconds { get; set; } = DefaultPollIntervalSeconds;

    /// <summary>Close the open recruitment on tenebris once the party fills up to 8 while it's open. The leader can open another any time.</summary>
    public bool CloseWhenPartyFull { get; set; } = true;

    /// <summary>Update tenebris from the game by itself once someone joined the party, when that's all that changed.</summary>
    public bool SyncWhenSomeoneJoins { get; set; } = true;

    // Version 2 configs may still carry an "Origin" (who was seated when the plugin opened a recruitment from the
    // listing; tenebris records them as occupants now) or a "LastApplied" (the plugin's recorded listing state, replaced
    // by reading the live listing). Dalamud's loader skips unknown properties.

    /// <summary>Show a compact Tenebris panel beside the party's own Party Finder windows (Recruitment Criteria, the party's listing's details).</summary>
    public bool ShowNextToPartyFinder { get; set; } = true;

    /// <summary>
    /// The compact panel floats on its own, wherever it's dragged, instead of following the Party Finder windows.
    /// Closing it docks it again.
    /// </summary>
    public bool DetachedPanel { get; set; }

    /// <summary>
    /// Mark the listings recruiting on tenebris in the game's Party Finder list. Sends the listings the player browses
    /// (their ids, recruiters and home worlds) to tenebris.
    /// </summary>
    public bool MarkRecruitingListings { get; set; } = true;

    /// <summary>Mark the friends on the token owner's friend list on pfsear.ch in the game's Friend List.</summary>
    public bool MarkListedFriends { get; set; } = true;

    /// <summary>Say in those badges' tooltips that clicking them changes the note and groups.</summary>
    public bool ShowFriendBadgeHint { get; set; } = true;

    /// <summary>Offer the friends who are only on the game's friend list too when holding a slot.</summary>
    public bool OfferGameFriends { get; set; }

    public bool NotifyToast { get; set; } = true;

    public bool NotifyChat { get; set; } = true;

    public ApplyMode ApplyMode { get; set; } = ApplyMode.EditListing;

    /// <summary>
    /// Press Recruit Members after writing the slots. When off (or when no duty is selected on a fresh listing) the
    /// plugin stops with the criteria window open, and the leader reviews and submits it in-game.
    /// </summary>
    public bool AutoSubmit { get; set; } = true;

    /// <summary>
    /// Call AgentLookingForGroup.PopulateRecruitmentCriteriaPopup after writing the slots so the window redraws.
    /// ClientStructs notes it "doesn't seem to respect the role flags"; turn off if it turns out to reset them.
    /// </summary>
    public bool RefreshCriteriaWindowAfterWrite { get; set; } = true;

    public int GetPollIntervalSeconds()
        => Math.Clamp(this.PollIntervalSeconds, MinimumPollIntervalSeconds, MaximumPollIntervalSeconds);

    /// <summary>The API URL: <see cref="BaseUrl"/> when it's set, otherwise <see cref="Server"/>'s.</summary>
    public string GetApiUrl() => TenebrisServers.ApiUrl(this.Server, this.BaseUrl);

    public TenebrisConnection GetConnection() => new(this.GetApiUrl(), this.Token.Trim());

    /// <summary>The website's base URL: <see cref="WebsiteUrl"/>, or the API URL when that's empty.</summary>
    public string GetWebsiteUrl() => WebsiteLinks.Base(this.WebsiteUrl, this.GetApiUrl());

    /// <summary>Either URL is overridden.</summary>
    public bool HasUrlOverride => !string.IsNullOrWhiteSpace(this.BaseUrl) || !string.IsNullOrWhiteSpace(this.WebsiteUrl);

    /// <summary>Brings a config saved by an older version up to date.</summary>
    /// <returns>Whether anything changed, and it needs saving.</returns>
    public bool Migrate()
    {
        if (this.Version >= CurrentVersion)
        {
            return false;
        }

        // Until 3 the URL was always typed in: one that names a server picks that server; anything else stays as the override.
        if (TenebrisServers.Match(this.BaseUrl) is { } server)
        {
            this.Server = server;
            this.BaseUrl = "";
        }

        // Until 4 a website URL naming a server stayed as the override, so links kept going there after picking another server.
        if (string.IsNullOrWhiteSpace(this.BaseUrl) && TenebrisServers.Match(this.WebsiteUrl) != null)
        {
            this.WebsiteUrl = "";
        }

        this.Version = CurrentVersion;
        return true;
    }
}
