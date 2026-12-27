using System;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Gui.PartyFinder.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Tenebris.Core.Browsing;
using Tenebris.Core.Model;

namespace Tenebris.Game;

/// <summary>
/// Learns the game's id of the local player's own listing when the player browses past it in the Party Finder's list or
/// opens its details. Never requests either. Framework thread only.
/// </summary>
/// <remarks>
/// Not <c>AgentLookingForGroup.OwnListingId</c>: it held 2 to 4 for listings whose id was five digits long, and 2 with
/// none up.
/// </remarks>
internal sealed unsafe class OwnListingWatcher : IDisposable
{
    private static readonly string[] DetailAddon = [PartyFinderUi.DetailAddon];

    private readonly IPartyFinderGui partyFinderGui;
    private readonly IAddonLifecycle addonLifecycle;
    private readonly IPlayerState playerState;
    private readonly IPluginLog log;
    private readonly OwnListingId id = new();

    public OwnListingWatcher(IPartyFinderGui partyFinderGui, IAddonLifecycle addonLifecycle, IPlayerState playerState, IPluginLog log)
    {
        this.partyFinderGui = partyFinderGui;
        this.addonLifecycle = addonLifecycle;
        this.playerState = playerState;
        this.log = log;
        partyFinderGui.ReceiveListing += this.OnReceiveListing;
        addonLifecycle.RegisterListener(AddonEvent.PostSetup, DetailAddon, this.OnDetailEvent);
        addonLifecycle.RegisterListener(AddonEvent.PostRefresh, DetailAddon, this.OnDetailEvent);
        addonLifecycle.RegisterListener(AddonEvent.PreFinalize, DetailAddon, this.OnDetailEvent);
    }

    /// <summary>The own listing's id while it's up, or null when it isn't or its id hasn't been seen yet.</summary>
    public ulong? Current => this.id.Current;

    /// <summary>Every frame, so that a listing ended and posted again isn't taken for the same one.</summary>
    public void Update() => this.id.Update(this.playerState.IsLoaded ? this.playerState.ContentId : 0, GameUi.IsRecruiting());

    public void Dispose()
    {
        this.partyFinderGui.ReceiveListing -= this.OnReceiveListing;
        this.addonLifecycle.UnregisterListener(this.OnDetailEvent);
    }

    private void OnReceiveListing(IPartyFinderListing listing, IPartyFinderListingEventArgs args)
    {
        try
        {
            if (this.IsOwn(listing))
            {
                this.id.Seen(listing.Id, fromDetails: false);
            }
        }
        catch (Exception e)
        {
            this.log.Error(e, "Reading the id of the own Party Finder listing failed");
        }
    }

    private void OnDetailEvent(AddonEvent type, AddonArgs args)
    {
        var agent = AgentLookingForGroup.Instance();
        if (agent != null && this.playerState.IsLoaded && this.playerState.ContentId != 0
            && agent->LastViewedListing.LeaderContentId == this.playerState.ContentId)
        {
            this.id.Seen(agent->LastViewedListing.ListingId, fromDetails: true);
        }
    }

    private bool IsOwn(IPartyFinderListing listing)
    {
        if (!this.playerState.IsLoaded || this.playerState.ContentId == 0)
        {
            return false;
        }

        return listing.ContentId == this.playerState.ContentId
               || new CharacterName(listing.Name.TextValue, listing.HomeWorld.ValueNullable?.Name.ExtractText() ?? "")
                   .IsSameAs(new CharacterName(this.playerState.CharacterName, this.playerState.HomeWorld.ValueNullable?.Name.ExtractText() ?? ""));
    }
}
