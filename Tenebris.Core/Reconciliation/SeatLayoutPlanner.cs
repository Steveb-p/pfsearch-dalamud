using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Tenebris.Core.Jobs;

namespace Tenebris.Core.Reconciliation;

/// <summary>One seat of the game's listing and what the plugin will do with it.</summary>
/// <param name="Mask">The mask to write, or null to leave the seat as the game has it (someone sits there).</param>
/// <param name="Position">The tenebris slot an open seat recruits for, if any.</param>
public sealed record SeatAssignment(int SeatIndex, ulong? Mask, int? Position, string Description);

public sealed record SeatLayoutPlan(
    IReadOnlyList<SeatAssignment> Seats,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings)
{
    public bool IsValid => this.Errors.Count == 0;
}

/// <summary>
/// Maps the desired tenebris slots onto the game's seats (<c>StoredRecruitmentInfo.SlotFlags[0..seatCount)</c>).
/// </summary>
/// <remarks>
/// Tenebris positions can't be used as seat indexes directly, because the game decides who sits where:
/// <list type="bullet">
/// <item>the leader is seat 0, and every party member is seated and locked to their own job; the game overwrites
/// whatever mask an occupied seat had (PfPresets: "a Black Mage already in the party took the pure-healer seat");</item>
/// <item>omitted seats are kept at the end: the game "will shuffle a listing into that shape itself" (PfPresets),
/// and PartyFinderPresets moves zero masks to the end "like how the game handles it by default".</item>
/// </list>
/// So: occupied seats are left alone, the open slots go into the free seats in tenebris order, and every remaining
/// free seat is omitted (that covers both reserved slots and seats the composition doesn't use).
/// </remarks>
public static class SeatLayoutPlanner
{
    public const int MaxSeats = 8;

    /// <param name="seatCount">Seats in the listing (<c>NumberOfSlotsInMainParty</c>).</param>
    /// <param name="seatOccupied">For each seat, whether the game has a party member in it (from <c>MemberContentIds</c>).</param>
    /// <param name="partySize">Members in the party including the leader (1 when solo).</param>
    public static SeatLayoutPlan Plan(IReadOnlyList<DesiredSlot> desired, int seatCount, IReadOnlyList<bool> seatOccupied, int partySize)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        if (seatCount is < 1 or > MaxSeats)
        {
            errors.Add($"The listing reports {seatCount} seats; only normal parties of 1-{MaxSeats} are supported.");
            return new SeatLayoutPlan([], errors, warnings);
        }

        if (desired.Count > seatCount)
        {
            errors.Add($"The recruitment has {desired.Count} slots but this listing only has {seatCount} seats. Is the right duty selected?");
        }

        if (partySize < 1 || partySize > seatCount)
        {
            errors.Add($"The party has {partySize} members but the listing only has {seatCount} seats.");
            return new SeatLayoutPlan([], errors, warnings);
        }

        var occupied = Enumerable.Range(0, seatCount).Select(i => i < seatOccupied.Count && seatOccupied[i]).ToArray();
        var occupiedCount = occupied.Count(o => o);
        if (occupiedCount != partySize)
        {
            // The game's seating didn't match the party (not populated yet, or a member mid-join). Assume the game
            // seats the party in the first seats, which is what it does for a fresh listing.
            warnings.Add($"The game reports {occupiedCount} occupied seat(s) for a party of {partySize}; assuming the party sits in the first {partySize}.");
            occupied = Enumerable.Range(0, seatCount).Select(i => i < partySize).ToArray();
        }

        if (!occupied[0])
        {
            warnings.Add("Seat 1 isn't marked as the leader's; leaving the game's seating as it is.");
        }

        var open = desired.Where(s => s.Kind == SlotKind.Open).OrderBy(s => s.Position).ToList();
        foreach (var slot in open.Where(s => s.Mask == PartyFinderSlotMask.Omitted))
        {
            errors.Add($"Slot {Reconciler.Label(slot.Position)} should be open but accepts no known job.");
        }

        var freeSeats = Enumerable.Range(0, seatCount).Where(i => !occupied[i]).ToList();
        if (open.Count > freeSeats.Count)
        {
            errors.Add($"{open.Count} slot(s) should be open but only {freeSeats.Count} seat(s) are free: someone in the party isn't on the roster and doesn't fit an open slot.");
        }

        // Every accepted member who isn't in yet needs a seat to join into. Someone holding a seat without a tenebris
        // slot (a co-leader running the listing with no registration, say) can leave too few.
        var reservedCount = desired.Count(s => s.Kind == SlotKind.Reserved);
        var seatsAfterOpen = freeSeats.Count - open.Count;
        if (open.Count <= freeSeats.Count && reservedCount > seatsAfterOpen)
        {
            errors.Add($"{reservedCount} accepted member(s) aren't in the party yet, but only {Math.Max(0, seatsAfterOpen)} seat(s) would be left for them: "
                       + $"the party and the recruitment's slots don't fit in {seatCount} seats. Someone in the party holds a seat without a pfsear.ch slot; "
                       + "give them one (a co-leader can register for a slot), or remove a slot.");
        }

        if (errors.Count > 0)
        {
            return new SeatLayoutPlan([], errors, warnings);
        }

        if (open.Count == 0 && !desired.Any(s => s.IsLetIn))
        {
            warnings.Add("No slot is open: the listing would recruit nobody, and the game may refuse to post it.");
        }

        var reserved = desired.Where(s => s.Kind == SlotKind.Reserved).OrderBy(s => s.Position).ToList();
        var seats = new List<SeatAssignment>();
        var openIndex = 0;
        var reservedIndex = 0;
        for (var seat = 0; seat < seatCount; seat++)
        {
            if (occupied[seat])
            {
                seats.Add(new SeatAssignment(seat, null, null, "party member (left as the game has it)"));
                continue;
            }

            if (openIndex < open.Count)
            {
                var slot = open[openIndex++];
                seats.Add(new SeatAssignment(seat, slot.Mask, slot.Position,
                    $"open for {PartyFinderSlotMask.Describe(slot.Mask)} (slot {Reconciler.Label(slot.Position)})"));
                continue;
            }

            if (reservedIndex < reserved.Count)
            {
                var slot = reserved[reservedIndex++];
                seats.Add(slot.IsLetIn
                    ? new SeatAssignment(seat, slot.Mask, slot.Position,
                        $"open for {PartyFinderSlotMask.Describe(slot.Mask)}, {slot.ReservedFor} to join with the password (slot {Reconciler.Label(slot.Position)})")
                    : new SeatAssignment(seat, PartyFinderSlotMask.Omitted, slot.Position,
                        $"omitted, {slot.ReservedFor} (slot {Reconciler.Label(slot.Position)})"));
                continue;
            }

            seats.Add(new SeatAssignment(seat, PartyFinderSlotMask.Omitted, null, "omitted (not in the composition)"));
        }

        foreach (var seat in seats.Where(s => s.Mask is { } m && !PartyFinderSlotMask.IsUiProducible(m)))
        {
            errors.Add($"Seat {(seat.SeatIndex + 1).ToString(CultureInfo.InvariantCulture)} would get mask {PartyFinderSlotMask.ToHex(seat.Mask!.Value)}, which the game's own window can't produce.");
        }

        return new SeatLayoutPlan(errors.Count == 0 ? seats : [], errors, warnings);
    }
}
