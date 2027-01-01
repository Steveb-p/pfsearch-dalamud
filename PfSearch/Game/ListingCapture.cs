using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Gui.PartyFinder.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using PfSearch.Core.Drafting;

namespace PfSearch.Game;

/// <summary>
/// Keeps the party leader's Party Finder listing as this client last received it, for a member sync.
/// </summary>
/// <remarks>
/// <para>Two inputs, both only what the game already has because the player opened the Party Finder:</para>
/// <list type="bullet">
/// <item>Dalamud's <c>IPartyFinderGui.ReceiveListing</c>, for each listing on a page of the list the player browses;</item>
/// <item>the listing's details (<c>LookingForGroupDetail</c>): when that window shows the party's listing, the game
/// holds it in <c>AgentLookingForGroup.LastViewedListing</c>, read on the window's setup, refresh and close, and live
/// while it's open. Details also say who sits in each seat (content ids), which the list doesn't.</item>
/// </list>
/// <para>This never requests or refreshes anything (that would be the automatic server interaction Dalamud forbids),
/// and never hides or changes a listing.</para>
/// </remarks>
internal sealed unsafe class ListingCapture : IDisposable
{
    private static readonly string[] DetailAddon = [PartyFinderUi.DetailAddon];

    private static readonly TimeSpan LeaderRefresh = TimeSpan.FromMilliseconds(250);

    private readonly IPartyFinderGui partyFinderGui;
    private readonly PartySnapshotProvider partyProvider;
    private readonly IPluginLog log;
    private readonly IAddonLifecycle addonLifecycle;
    private readonly IGameGui gameGui;
    private readonly GameLookups gameData;
    private readonly object gate = new();

    private CapturedListing? latest;
    private CapturedListing? latestFromAnyMember;
    private SeatedMember? leader;
    private IReadOnlyList<SeatedMember> members = [];
    private DateTime leaderReadAt = DateTime.MinValue;

    public ListingCapture(
        IPartyFinderGui partyFinderGui,
        PartySnapshotProvider partyProvider,
        IAddonLifecycle addonLifecycle,
        IGameGui gameGui,
        GameLookups gameData,
        IPluginLog log)
    {
        this.partyFinderGui = partyFinderGui;
        this.partyProvider = partyProvider;
        this.addonLifecycle = addonLifecycle;
        this.gameGui = gameGui;
        this.gameData = gameData;
        this.log = log;
        this.partyFinderGui.ReceiveListing += this.OnReceiveListing;
        addonLifecycle.RegisterListener(AddonEvent.PostSetup, DetailAddon, this.OnDetailEvent);
        addonLifecycle.RegisterListener(AddonEvent.PostRefresh, DetailAddon, this.OnDetailEvent);
        addonLifecycle.RegisterListener(AddonEvent.PreFinalize, DetailAddon, this.OnDetailEvent);
    }

    /// <summary>The last listing received from whoever led the party at the time, or null. Framework thread.</summary>
    public CapturedListing? Latest
    {
        get
        {
            // While the party's listing's details are open, they're current: read them again.
            if (GameUi.IsAddonOpen(this.gameGui, PartyFinderUi.DetailAddon))
            {
                this.CaptureFromDetails(forceParty: false);
            }

            lock (this.gate)
            {
                return this.latest;
            }
        }
    }

    /// <summary>For the debug dump: the last listing whose recruiter looked like anyone in the party (name, or content id).</summary>
    public CapturedListing? LatestFromAnyMember
    {
        get { lock (this.gate) { return this.latestFromAnyMember; } }
    }

    public void Dispose()
    {
        this.partyFinderGui.ReceiveListing -= this.OnReceiveListing;
        this.addonLifecycle.UnregisterListener(this.OnDetailEvent);
    }

    /// <summary>Whether the listing details the game holds are the current party leader's listing (yours, when you lead). Framework thread.</summary>
    public bool DetailsShowPartyLeadersListing()
    {
        var agent = AgentLookingForGroup.Instance();
        if (agent == null || agent->LastViewedListing.LeaderContentId == 0)
        {
            return false;
        }

        var leader = this.partyProvider.Capture().PartyLeader();
        return leader != null && leader.ContentId == agent->LastViewedListing.LeaderContentId;
    }

    /// <summary>
    /// Whether the open details still hold everyone in the party. For a member they stay as the game received them, so
    /// someone who left, or joined into a seat that can't be told, makes them out of date. Framework thread.
    /// </summary>
    public bool DetailsMatchParty()
    {
        var party = this.partyProvider.Capture();
        return party.IsLocalPlayerLeader || this.Latest is not { } listing || JoinedSince.LinesUp(listing, party.ToSeatedMembers());
    }

    private void OnDetailEvent(AddonEvent type, AddonArgs args) => this.CaptureFromDetails(forceParty: true);

    /// <summary>Takes the listing the details window shows (or last showed), if it's the party leader's.</summary>
    private void CaptureFromDetails(bool forceParty)
    {
        try
        {
            var agent = AgentLookingForGroup.Instance();
            if (agent == null)
            {
                return;
            }

            var d = &agent->LastViewedListing;
            if (d->ListingId == 0 || d->LeaderContentId == 0)
            {
                return;
            }

            this.RefreshParty(forceParty);
            if (this.members.Count == 0)
            {
                return;
            }

            var seats = new List<CapturedSeat>();
            for (var i = 0; i < 8; i++)
            {
                seats.Add(new CapturedSeat(d->SlotFlags[i], d->Jobs[i], d->MemberContentIds[i]));
            }

            var dutyType = GameLookups.DutyTypeOf(d->Category);
            var captured = new CapturedListing(
                d->ListingId,
                d->LeaderString,
                this.gameData.WorldName(d->HomeWorld),
                d->LeaderContentId,
                seats,
                d->TotalSlots,
                d->SlotsFilled,
                d->NumberOfParties,
                DateTimeOffset.UtcNow,
                FromDetails: true)
            {
                Comment = GameLookups.Comment(d->Comment),
                Duty = this.gameData.Duty(dutyType, d->DutyId),
                PartySize = this.gameData.PartySize(dutyType, d->DutyId),
            };
            this.Keep(captured);
        }
        catch (Exception e)
        {
            this.log.Error(e, "Reading the Party Finder listing details failed");
        }
    }

    private void RefreshParty(bool force)
    {
        var now = DateTime.UtcNow;
        if (!force && now - this.leaderReadAt <= LeaderRefresh)
        {
            return;
        }

        var party = this.partyProvider.Capture();
        this.members = party.IsInParty ? party.ToSeatedMembers() : [];
        this.leader = party.IsInParty && !party.IsLocalPlayerLeader ? party.PartyLeader() : null;
        this.leaderReadAt = now;
    }

    private void Keep(CapturedListing captured)
    {
        if (!this.members.Any(m => m.ContentId == captured.RecruiterContentId || string.Equals(m.Name, captured.RecruiterName, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        lock (this.gate)
        {
            this.latestFromAnyMember = captured;
            if (this.leader != null && captured.IsListingOf(this.leader))
            {
                this.latest = captured;
            }
        }
    }

    private void OnReceiveListing(IPartyFinderListing listing, IPartyFinderListingEventArgs args)
    {
        try
        {
            // Many listings arrive per page; read the party at most a few times a second.
            this.RefreshParty(force: false);
            if (this.members.Count == 0)
            {
                return;
            }

            var recruiterName = listing.Name.TextValue;
            if (!this.members.Any(m => m.ContentId == listing.ContentId || string.Equals(m.Name, recruiterName, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            this.Keep(new CapturedListing(
                listing.Id,
                recruiterName,
                listing.HomeWorld.ValueNullable?.Name.ExtractText() ?? "",
                listing.ContentId,
                listing.Slots.Zip(listing.RawJobsPresent.Concat(Enumerable.Repeat((byte)0, 8)))
                    .Select(pair => new CapturedSeat(pair.First.Accepting.Aggregate(0UL, (mask, job) => mask | (ulong)job), pair.Second))
                    .ToList(),
                listing.SlotsAvailable,
                listing.SlotsFilled,
                listing.Parties,
                DateTimeOffset.UtcNow)
            {
                Comment = listing.Description.TextValue,
                Duty = this.gameData.Duty((byte)listing.DutyType, listing.RawDuty),
                PartySize = this.gameData.PartySize((byte)listing.DutyType, listing.RawDuty),
            });
        }
        catch (Exception e)
        {
            this.log.Error(e, "Reading a received Party Finder listing failed");
        }
    }
}
