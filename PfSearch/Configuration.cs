using System;
using Dalamud.Configuration;
using Newtonsoft.Json;
using PfSearch.Core.Api;
using PfSearch.Core.Ui;

namespace PfSearch;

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

    public const int CurrentVersion = 5;

    // 2: recruitments replaced runs; SelectedRunId is gone.
    // 3: the server is picked (Server); BaseUrl only overrides it, and one naming a server became that Server (Migrate).
    // 4: a WebsiteUrl naming a server, left over from typing the URLs in, is cleared: links follow the picked Server (Migrate).
    // 5: pfsear.ch is the only server; Server is gone, and a URL naming pfsear.ch is cleared (Migrate).
    public int Version { get; set; } = CurrentVersion;

    /// <summary>Debug override of pfsear.ch's URL, e.g. http://localhost:8124; empty uses pfsear.ch.</summary>
    public string BaseUrl { get; set; } = "";

    /// <summary>The plugin token, from connecting through the browser or pasted from the pfsear.ch Settings page. Stored in plain text in the plugin config file.</summary>
    public string Token { get; set; } = "";

    /// <summary>
    /// Debug override of where the leader's browser reaches pfsear.ch, for every link the plugin opens; empty means the
    /// API URL. They can differ: the game (under Wine, say) may reach pfsear.ch at http://localhost:8124 while the browser
    /// is signed in at https://tenebris-server.wip.
    /// </summary>
    public string WebsiteUrl { get; set; } = "";

    /// <summary>
    /// Check pfsear.ch on its own, as changes happen, or every <see cref="PollIntervalSeconds"/> while it can't say when
    /// they do: new registrations notify, and each check keeps the recruitment open; not while logged out, or on another
    /// character than it's for. Off (the default), the plugin only checks when one of its windows opens, on Refresh, and
    /// after the leader's own actions.
    /// </summary>
    public bool BackgroundChecks { get; set; }

    public int PollIntervalSeconds { get; set; } = DefaultPollIntervalSeconds;

    /// <summary>Close the open recruitment on pfsear.ch once the party fills up to 8 while it's open. The leader can open another any time.</summary>
    public bool CloseWhenPartyFull { get; set; } = true;

    /// <summary>Update pfsear.ch from the game by itself once someone joined or left the party, when that's all that changed.</summary>
    [JsonProperty("SyncWhenSomeoneJoins")]
    public bool SyncWhenPartyChanges { get; set; } = true;

    // Version 2 configs may still carry an "Origin" (who was seated when the plugin opened a recruitment from the
    // listing; pfsear.ch records them as occupants now) or a "LastApplied" (the plugin's recorded listing state, replaced
    // by reading the live listing). Dalamud's loader skips unknown properties.

    /// <summary>Show a compact pfsear.ch panel beside the party's own Party Finder windows (Recruitment Criteria, the party's listing's details).</summary>
    public bool ShowNextToPartyFinder { get; set; } = true;

    /// <summary>
    /// The compact panel floats on its own, wherever it's dragged, instead of following the Party Finder windows.
    /// Closing it docks it again.
    /// </summary>
    public bool DetachedPanel { get; set; }

    /// <summary>
    /// Mark the listings recruiting on pfsear.ch in the game's Party Finder list. Sends the listings the player browses
    /// (their ids, recruiters and home worlds) to pfsear.ch.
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

    /// <summary>The API URL: <see cref="BaseUrl"/> when it's set, otherwise pfsear.ch's.</summary>
    public string GetApiUrl() => PfSearchServer.ApiUrl(this.BaseUrl);

    public PfSearchConnection GetConnection() => new(this.GetApiUrl(), this.Token.Trim());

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

        // Until 3 the URL was always typed in: pfsear.ch's isn't an override; anything else stays as one.
        if (PfSearchServer.IsUrl(this.BaseUrl))
        {
            this.BaseUrl = "";
        }

        // Until 4 so was the website's.
        if (string.IsNullOrWhiteSpace(this.BaseUrl) && PfSearchServer.IsUrl(this.WebsiteUrl))
        {
            this.WebsiteUrl = "";
        }

        this.Version = CurrentVersion;
        return true;
    }
}
