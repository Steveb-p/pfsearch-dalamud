using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Gui.PartyFinder.Types;
using Dalamud.Plugin.Services;
using Tenebris.Core.Drafting;

namespace Tenebris.Game;

/// <summary>
/// Keeps the party leader's Party Finder listing as this client last received it, for a member sync.
/// </summary>
/// <remarks>
/// Listens to Dalamud's <c>IPartyFinderGui.ReceiveListing</c>, which fires for the listings the game is already
/// receiving because the player opened or browsed the Party Finder. This never requests or refreshes anything (that
/// would be the automatic server interaction Dalamud forbids), and never hides or changes a listing.
/// </remarks>
internal sealed class ListingCapture : IDisposable
{
    private static readonly TimeSpan LeaderRefresh = TimeSpan.FromMilliseconds(250);

    private readonly IPartyFinderGui partyFinderGui;
    private readonly PartySnapshotProvider partyProvider;
    private readonly IPluginLog log;
    private readonly object gate = new();

    private CapturedListing? latest;
    private CapturedListing? latestFromAnyMember;
    private SeatedMember? leader;
    private IReadOnlyList<SeatedMember> members = [];
    private DateTime leaderReadAt = DateTime.MinValue;

    public ListingCapture(IPartyFinderGui partyFinderGui, PartySnapshotProvider partyProvider, IPluginLog log)
    {
        this.partyFinderGui = partyFinderGui;
        this.partyProvider = partyProvider;
        this.log = log;
        this.partyFinderGui.ReceiveListing += this.OnReceiveListing;
    }

    /// <summary>The last listing received from whoever led the party at the time, or null.</summary>
    public CapturedListing? Latest
    {
        get { lock (this.gate) { return this.latest; } }
    }

    /// <summary>For the debug dump: the last listing whose recruiter looked like anyone in the party (name, or content id).</summary>
    public CapturedListing? LatestFromAnyMember
    {
        get { lock (this.gate) { return this.latestFromAnyMember; } }
    }

    public void Dispose() => this.partyFinderGui.ReceiveListing -= this.OnReceiveListing;

    private void OnReceiveListing(IPartyFinderListing listing, IPartyFinderListingEventArgs args)
    {
        try
        {
            // Many listings arrive per page; read the party at most a few times a second.
            var now = DateTime.UtcNow;
            if (now - this.leaderReadAt > LeaderRefresh)
            {
                var party = this.partyProvider.Capture();
                this.members = party.IsInParty ? party.ToSeatedMembers() : [];
                this.leader = party.IsInParty && !party.IsLocalPlayerLeader ? party.PartyLeader() : null;
                this.leaderReadAt = now;
            }

            if (this.members.Count == 0)
            {
                return;
            }

            var recruiterName = listing.Name.TextValue;
            if (!this.members.Any(m => m.ContentId == listing.ContentId || string.Equals(m.Name, recruiterName, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            var captured = new CapturedListing(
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
                DateTimeOffset.UtcNow);
            lock (this.gate)
            {
                this.latestFromAnyMember = captured;
                if (this.leader != null && captured.IsListingOf(this.leader))
                {
                    this.latest = captured;
                }
            }

            this.log.Debug($"Captured the party leader's listing {listing.Id}: {listing.SlotsFilled}/{listing.SlotsAvailable} filled.");
        }
        catch (Exception e)
        {
            this.log.Error(e, "Reading a received Party Finder listing failed");
        }
    }
}
