using System;
using System.Collections.Generic;
using System.Linq;
using Tenebris.Core.Jobs;
using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;

namespace Tenebris.Core.Drafting;

/// <summary>The listing a saved party wants: the party's seats, those omitted for whoever is coming, and the rest open.</summary>
/// <param name="Slots">The standard setup's positions: seated for the party, reserved (omitted) for who's coming, the rest open for their jobs.</param>
/// <param name="Placement">Who of <see cref="Coming"/> each reserved position is for.</param>
/// <param name="Standards">For each slot, the standard position it stands for (MT … R2), or null for the party's own.</param>
/// <param name="Problems">What stops writing it: an empty list means it can be written.</param>
public sealed record SavedPartyListingPlan(
    IReadOnlyList<DesiredSlot> Slots,
    IReadOnlyList<string?> Standards,
    IReadOnlyList<SavedPartyMember> InParty,
    IReadOnlyList<SavedPartyMember> ToHold,
    SavedPartyPlacement Placement,
    IReadOnlyList<string> Problems)
{
    public bool CanWrite => this.Problems.Count == 0;
}

/// <summary>
/// Sets a listing up for a saved party, as its leader would by hand: the standard setup, with the party in game on the
/// positions their jobs take, a seat omitted for each member coming who isn't in the party yet (on their own position,
/// else for the job highest on their list), and every other position open for its jobs.
/// </summary>
public static class SavedPartyListing
{
    /// <param name="coming">Ids of the members coming; null for everyone.</param>
    /// <param name="party">Everyone in the game's party, the leader included, with their current jobs.</param>
    /// <param name="seatCount">The listing's seats.</param>
    /// <param name="guests">Ids of the members not coming whose seat is omitted for a guest instead of open.</param>
    public static SavedPartyListingPlan Plan(SavedParty saved, IEnumerable<int>? coming, IReadOnlyList<PartyMember> party, int seatCount, IEnumerable<int>? guests = null)
    {
        var toHold = SavedPartyHolds.NotInParty(saved, party.Select(m => new CharacterName(m.Name, m.World)));
        var inParty = saved.Members.Except(toHold).ToList();
        var comingIds = (coming ?? toHold.Select(m => m.Id)).ToHashSet();
        var comingMembers = toHold.Where(m => comingIds.Contains(m.Id)).ToList();
        var none = SavedPartyPlacement.None(0);
        if (seatCount != Positions.All.Count)
        {
            return new SavedPartyListingPlan([], [], inParty, toHold, none, [$"The duty has {seatCount} seats: setting a listing up from a saved party takes a full party of {Positions.All.Count}."]);
        }

        var offJob = party.Where(m => m.JobCode == null || !Positions.All.Any(p => Positions.JobsOf(p).Contains(m.JobCode, StringComparer.OrdinalIgnoreCase))).ToList();
        if (offJob.Count > 0)
        {
            return new SavedPartyListingPlan([], [], inParty, toHold, none,
                [$"{string.Join(", ", offJob.Select(m => m.NameWithWorld))} {(offJob.Count == 1 ? "isn't" : "aren't")} on a combat job a seat takes. Change job first."]);
        }

        if (party.Count >= seatCount)
        {
            return new SavedPartyListingPlan([], [], inParty, toHold, none, ["Your party is full: there's nothing to recruit for."]);
        }

        var left = StandardHolds.Missing(party.Select(m => (IReadOnlyList<string>)[m.JobCode!]).ToList(), seatCount);
        if (left.Count != seatCount - party.Count)
        {
            return new SavedPartyListingPlan([], [], inParty, toHold, none,
                ["Your party's jobs don't fit the standard setup (two tanks, a pure and a shield healer, two melee, a physical ranged and a caster), so its seats can't be set up from a saved party."]);
        }

        var placement = SavedPartyHolds.Place(left, comingMembers, toHold.Except(comingMembers).Where(m => guests?.Contains(m.Id) == true).ToList());
        var slots = new List<DesiredSlot>();
        foreach (var member in party)
        {
            slots.Add(new DesiredSlot
            {
                Position = slots.Count,
                Kind = SlotKind.Seated,
                AcceptedJobs = [member.JobCode!],
                Mask = PartyFinderSlotMask.ForJob(member.JobCode!),
                MemberName = member.Name,
                MemberWorld = member.World,
                MemberJob = member.JobCode,
            });
        }

        for (var i = 0; i < left.Count; i++)
        {
            var hold = placement.Holds[i];
            slots.Add(hold == null
                ? new DesiredSlot { Position = slots.Count, Kind = SlotKind.Open, AcceptedJobs = left[i].Jobs, Mask = PartyFinderSlotMask.ForJobs(left[i].Jobs) }
                : hold.Use == SeatUse.Guest ? new DesiredSlot
                {
                    Position = slots.Count,
                    Kind = SlotKind.Reserved,
                    AcceptedJobs = left[i].Jobs,
                    Mask = PartyFinderSlotMask.Omitted,
                    MemberJob = left[i].Jobs[0],
                    MemberFlexJobs = left[i].Jobs.Skip(1).ToList(),
                }
                : new DesiredSlot
                {
                    Position = slots.Count,
                    Kind = SlotKind.Reserved,
                    AcceptedJobs = hold.Jobs,
                    Mask = PartyFinderSlotMask.Omitted,
                    MemberName = hold.Member.Name,
                    MemberWorld = hold.Member.World,
                    MemberJob = hold.Jobs[0],
                    MemberFlexJobs = hold.Jobs.Skip(1).ToList(),
                });
        }

        return new SavedPartyListingPlan(slots, party.Select(_ => (string?)null).Concat(left.Select(l => l.Standard)).ToList(), inParty, toHold, placement, []);
    }
}
