using System;

namespace Tenebris.Core.Drafting;

public enum SyncSourceKind
{
    /// <summary>Nothing to sync from right now; <see cref="SyncSource.Reason"/> says why.</summary>
    None,

    /// <summary>The local player is the party leader with their listing up: read it from the game's own recruitment data.</summary>
    OwnListing,

    /// <summary>Someone else leads the party: use their listing as this client last received it in the Party Finder.</summary>
    CapturedListing,
}

/// <param name="Reason">For <see cref="SyncSourceKind.None"/>: what the player has to do. Otherwise a one-line description of the source.</param>
public sealed record SyncSource(SyncSourceKind Kind, string Reason)
{
    /// <summary>
    /// Which data a sync uses: the leader's own listing when they're the party leader with it up, else the party
    /// leader's listing as last received while browsing the Party Finder, if it's fresh. Never triggers a refresh.
    /// </summary>
    /// <param name="partyLeader">The in-game party leader, or null when solo or unknown.</param>
    /// <param name="captured">The last listing received from the current party leader, or null.</param>
    public static SyncSource Choose(bool isLocalPlayerPartyLeader, bool ownListingUp, SeatedMember? partyLeader, CapturedListing? captured, DateTimeOffset now)
    {
        if (isLocalPlayerPartyLeader)
        {
            return ownListingUp
                ? new SyncSource(SyncSourceKind.OwnListing, "Uses your own listing, read from the game.")
                : new SyncSource(SyncSourceKind.None, "Put your Party Finder listing up first.");
        }

        if (partyLeader == null)
        {
            return new SyncSource(SyncSourceKind.None, "You're not in a party.");
        }

        if (captured == null || !captured.IsListingOf(partyLeader))
        {
            return new SyncSource(SyncSourceKind.None,
                $"{partyLeader.NameWithWorld} leads the party. Open the Party Finder and find their listing, so this client receives it, then sync.");
        }

        var age = MemberSyncBuilder.FormatAge(captured.Age(now));
        return captured.IsFresh(now)
            ? new SyncSource(SyncSourceKind.CapturedListing, $"Uses {partyLeader.NameWithWorld}'s listing as the Party Finder showed it {age} ago.")
            : new SyncSource(SyncSourceKind.None,
                $"{partyLeader.NameWithWorld}'s listing was last seen {age} ago. Open the Party Finder and find it again, then sync.");
    }
}
