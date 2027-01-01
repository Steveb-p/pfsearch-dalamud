using System;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using PfSearch.Core.Drafting;

namespace PfSearch.Game;

/// <summary>
/// Notes when the Recruitment Criteria window (<c>LookingForGroupCondition</c>) shows the party's criteria, and keeps
/// what <c>StoredRecruitmentInfo</c> held at that moment, for a member sync. Only observes the game's own window
/// events; never opens or refreshes anything. Framework thread.
/// </summary>
internal sealed class CriteriaWatcher : IDisposable
{
    private static readonly string[] Events = [PartyFinderUi.ConditionAddon];

    private readonly IAddonLifecycle addonLifecycle;
    private readonly IGameGui gameGui;
    private readonly ListingReader listingReader;
    private readonly IPluginLog log;

    private CriteriaSnapshot? last;

    public CriteriaWatcher(IAddonLifecycle addonLifecycle, IGameGui gameGui, ListingReader listingReader, IPluginLog log)
    {
        this.addonLifecycle = addonLifecycle;
        this.gameGui = gameGui;
        this.listingReader = listingReader;
        this.log = log;
        addonLifecycle.RegisterListener(AddonEvent.PostSetup, Events, this.OnWindowEvent);
        addonLifecycle.RegisterListener(AddonEvent.PostRefresh, Events, this.OnWindowEvent);
        addonLifecycle.RegisterListener(AddonEvent.PreFinalize, Events, this.OnWindowEvent);
    }

    /// <summary>The criteria as of now while the window is open, else as of its last setup, refresh or close; null if never seen.</summary>
    public CriteriaSnapshot? Current()
    {
        if (GameUi.IsAddonOpen(this.gameGui, PartyFinderUi.ConditionAddon) && this.Read(DateTimeOffset.UtcNow, windowOpen: true) is { } live)
        {
            return live;
        }

        return this.last;
    }

    public void Dispose() => this.addonLifecycle.UnregisterListener(this.OnWindowEvent);

    private void OnWindowEvent(AddonEvent type, AddonArgs args)
    {
        if (this.Read(DateTimeOffset.UtcNow, windowOpen: false) is { } snapshot)
        {
            this.last = snapshot;
            this.log.Debug($"Recruitment Criteria {type}: {snapshot.Seats.Count} seat(s) kept for a member sync.");
        }
    }

    private CriteriaSnapshot? Read(DateTimeOffset now, bool windowOpen)
        => this.listingReader.Read(out _) is { } read
            ? new CriteriaSnapshot(read.Listing.Seats, now, windowOpen, read.Duty, read.Listing.Comment)
            : null;
}
