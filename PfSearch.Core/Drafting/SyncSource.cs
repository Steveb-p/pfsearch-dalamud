using System;
using System.Collections.Generic;

namespace PfSearch.Core.Drafting;

public enum SyncSourceKind
{
    /// <summary>Nothing to sync from right now; <see cref="SyncSource.Reason"/> says why.</summary>
    None,

    /// <summary>The local player is the party leader with their listing up: read it from the game's own recruitment data.</summary>
    OwnListing,

    /// <summary>Someone else leads the party: use the party's Recruitment Criteria as this client last held them.</summary>
    Criteria,

    /// <summary>Someone else leads the party: use their listing as this client last received it in the Party Finder.</summary>
    CapturedListing,

    /// <summary>
    /// The party fills the recruitment, so the game has closed the listing: use the party alone, everyone on the job
    /// they're on now. There's no open seat to lose.
    /// </summary>
    Party,
}

/// <param name="Reason">For <see cref="SyncSourceKind.None"/>: what the player has to do. Otherwise a one-line description of the source.</param>
public sealed record SyncSource(SyncSourceKind Kind, string Reason)
{
    private const string FullPartyReason = "The party is full, so the listing is gone: uses the party as it is, everyone on the job they're on now.";

    /// <summary>
    /// Which data a sync uses, in this order: the party leader's own listing (they're the party leader with it up);
    /// the party's Recruitment Criteria when they're fresh and consistent; the party alone when it's full (the leader's
    /// listing is gone then); the party leader's listing as last received while browsing the Party Finder, if fresh;
    /// else nothing, with what to do. Never triggers a refresh.
    /// </summary>
    /// <param name="partyLeader">The in-game party leader, or null when solo or unknown.</param>
    /// <param name="criteria">The Recruitment Criteria check, or null when the window hasn't been opened.</param>
    /// <param name="captured">The last listing received from anyone in the party, or null.</param>
    /// <param name="partyFull">The party fills the recruitment (<see cref="PartySyncBuilder.Fills"/>); never for a draft.</param>
    public static SyncSource Choose(
        bool isLocalPlayerPartyLeader,
        bool ownListingUp,
        SeatedMember? partyLeader,
        CriteriaCheck? criteria,
        CapturedListing? captured,
        DateTimeOffset now,
        bool partyFull = false)
    {
        if (isLocalPlayerPartyLeader)
        {
            if (ownListingUp)
            {
                return new SyncSource(SyncSourceKind.OwnListing, "Uses your own listing, read from the game.");
            }

            return partyFull
                ? new SyncSource(SyncSourceKind.Party, FullPartyReason)
                : new SyncSource(SyncSourceKind.None, "Put your Party Finder listing up first.");
        }

        if (partyLeader == null)
        {
            return new SyncSource(SyncSourceKind.None, "You're not in a party.");
        }

        if (criteria is { Usable: true })
        {
            return new SyncSource(SyncSourceKind.Criteria, criteria.Reason);
        }

        // A listing received before the party filled up would leave newcomers out; the party itself can't be out of date.
        if (partyFull)
        {
            return new SyncSource(SyncSourceKind.Party, FullPartyReason);
        }

        var ownCaptured = captured != null && captured.IsListingOf(partyLeader) ? captured : null;
        if (ownCaptured != null && ownCaptured.IsFresh(now))
        {
            return new SyncSource(SyncSourceKind.CapturedListing,
                $"Uses {partyLeader.NameWithWorld}'s listing as the Party Finder showed it {MemberSyncBuilder.FormatAge(ownCaptured.Age(now))} ago.");
        }

        var why = new List<string>();
        if (criteria is { Usable: false })
        {
            why.Add(criteria.Reason);
        }

        why.Add(ownCaptured == null
            ? $"Open Recruitment Criteria for your party, or find {partyLeader.NameWithWorld}'s listing in the Party Finder, then sync."
            : $"{partyLeader.NameWithWorld}'s listing was last seen {MemberSyncBuilder.FormatAge(ownCaptured.Age(now))} ago. Open the Party Finder and find it again, or open Recruitment Criteria, then sync.");
        return new SyncSource(SyncSourceKind.None, string.Join(" ", why));
    }
}
