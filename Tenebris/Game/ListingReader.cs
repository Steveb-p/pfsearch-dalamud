using System;
using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Tenebris.Core.Drafting;
using Tenebris.Core.Reconciliation;

namespace Tenebris.Game;

/// <summary>The leader's live listing, as read out of the game, plus its duty as tenebris keys it.</summary>
internal sealed record ListingRead(ListingSnapshot Listing, byte DutyType, ushort DutyId, ResolvedDuty Duty);

/// <summary>
/// Reads the leader's Party Finder listing from <c>AgentLookingForGroup.StoredRecruitmentInfo</c> and the game's own
/// sheets. Local only: memory and game data, nothing sent to the game server or anywhere else. Framework thread only.
/// </summary>
/// <remarks>
/// TODO(in-game): this assumes StoredRecruitmentInfo holds the live listing while recruiting (PfPresets reads it as
/// such, e.g. its slot adjuster). It's also what the Recruitment Criteria window edits, so if it ever turns out to hold
/// something else outside that window, open your listing's Edit window first.
/// </remarks>
internal sealed unsafe class ListingReader(GameLookups gameData)
{
    public ListingRead? Read(out string error)
    {
        if (this.ReadSeats(out error) is not { } listing)
        {
            return null;
        }

        var info = &AgentLookingForGroup.Instance()->StoredRecruitmentInfo;
        var dutyType = *((byte*)info + PartyFinderUi.DutyTypeOffset);
        var dutyId = info->SelectedDutyId;
        return new ListingRead(listing, dutyType, dutyId, gameData.Duty(dutyType, dutyId));
    }

    /// <summary>The game's id of the local player's own listing while it's up (<c>AgentLookingForGroup.OwnListingId</c>), or null.</summary>
    public ulong? ReadListingId()
    {
        var agent = AgentLookingForGroup.Instance();
        return agent == null || agent->OwnListingId == 0 ? null : agent->OwnListingId;
    }

    /// <summary>The listing's privacy: <c>StoredRecruitmentInfo.Password</c>, decoded (see <see cref="PartyFinderUi.DecodePassword"/>).</summary>
    public ListingPrivacy? ReadPrivacy()
    {
        var agent = AgentLookingForGroup.Instance();
        return agent == null ? null : PartyFinderUi.DecodePassword(agent->StoredRecruitmentInfo.Password);
    }

    /// <summary>The seats and comment only: cheap enough to read every update (no sheet lookups).</summary>
    public ListingSnapshot? ReadSeats(out string error)
    {
        var agent = AgentLookingForGroup.Instance();
        if (agent == null)
        {
            error = "The Party Finder agent isn't available.";
            return null;
        }

        var info = &agent->StoredRecruitmentInfo;
        if (info->NumberOfGroups > 1)
        {
            error = "Your listing is an alliance listing; only normal parties can be turned into a recruitment.";
            return null;
        }

        int seatCount = info->NumberOfSlotsInMainParty;
        if (seatCount is < 1 or > SeatLayoutPlanner.MaxSeats)
        {
            error = $"Your listing reports {seatCount} seats; expected 1-8.";
            return null;
        }

        var seats = new List<ListingSeat>();
        for (var i = 0; i < seatCount; i++)
        {
            seats.Add(new ListingSeat(i, info->SlotFlags[i], info->MemberContentIds[i]));
        }

        error = "";
        return new ListingSnapshot(seats, GameLookups.Comment(info->Comment));
    }
}
