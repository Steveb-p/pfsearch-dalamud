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

    // 2: recruitments replaced runs; SelectedRunId is gone.
    public int Version { get; set; } = 2;

    /// <summary>tenebris base URL, e.g. https://tenebris.example.com</summary>
    public string BaseUrl { get; set; } = "";

    /// <summary>Personal plugin token from the tenebris Settings page. Stored in plain text in the plugin config file.</summary>
    public string Token { get; set; } = "";

    /// <summary>
    /// Where the leader's browser reaches tenebris, for every link the plugin opens; empty means the API URL. They can
    /// differ: the game (under Wine, say) may reach tenebris at http://localhost:8124 while the browser is signed in at
    /// https://tenebris.example.
    /// </summary>
    public string WebsiteUrl { get; set; } = "";

    public int PollIntervalSeconds { get; set; } = DefaultPollIntervalSeconds;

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

    public bool NotifyToast { get; set; } = true;

    public bool NotifyChat { get; set; } = true;

    public ApplyMode ApplyMode { get; set; } = ApplyMode.EditListing;

    /// <summary>
    /// Apply also makes the listing private with the recruitment's password (as ticking Private in Recruitment Criteria
    /// does), and the live comparison checks it. Only takes effect while the recruitment has a password.
    /// </summary>
    public bool PrivateWithPassword { get; set; }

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

    public TenebrisConnection GetConnection() => new(this.BaseUrl.Trim(), this.Token.Trim());

    /// <summary>The website's base URL: <see cref="WebsiteUrl"/>, or the API URL when that's empty.</summary>
    public string GetWebsiteUrl() => WebsiteLinks.Base(this.WebsiteUrl, this.BaseUrl);
}
