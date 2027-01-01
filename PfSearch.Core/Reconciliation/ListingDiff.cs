using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using PfSearch.Core.Drafting;
using PfSearch.Core.Jobs;

namespace PfSearch.Core.Reconciliation;

public enum ChangeKind
{
    /// <summary>No listing is up: posting one sets every seat.</summary>
    NotPosted,

    /// <summary>A free seat is open for other jobs than the slot it stands for.</summary>
    JobsDiffer,

    /// <summary>The listing omits a seat that should be open.</summary>
    SeatToOpen,

    /// <summary>The listing has a seat open that should be omitted (reserved, or not in the composition).</summary>
    SeatToOmit,

    /// <summary>The listing should be private with the recruitment's password, and isn't (or has another).</summary>
    PrivacyDiffers,
}

/// <param name="RequiresApply">Whether the listing has to change for this; false for what's only shown.</param>
/// <param name="Key">Stable identity of this change, used to notify once per change.</param>
public sealed record PendingChange(int Position, ChangeKind Kind, bool RequiresApply, string Description, string Key);

/// <summary>One seat of the party's listing as a source shows it.</summary>
/// <param name="Mask">The seat's accepted jobs (0: omitted). Not compared for an occupied seat.</param>
/// <param name="Occupied">A party member sits there; the game locks the seat to them.</param>
public sealed record LiveSeat(ulong Mask, bool Occupied);

/// <summary>A free seat that isn't what the recruitment needs.</summary>
/// <param name="Expected">The mask the seat should have: set when a slot should be open there.</param>
/// <param name="Actual">The mask the listing has: set when it's open there.</param>
/// <param name="Slot">The slot it stands for: the open slot (with <paramref name="Expected"/>), or the reserved one it should be omitted for.</param>
public sealed record SeatMismatch(ulong? Expected, ulong? Actual, DesiredSlot? Slot)
{
    public ChangeKind Kind => (this.Expected, this.Actual) switch
    {
        ({ }, { }) => ChangeKind.JobsDiffer,
        ({ }, null) => ChangeKind.SeatToOpen,
        _ => ChangeKind.SeatToOmit,
    };
}

/// <summary>How the party's listing compares with what the recruitment needs.</summary>
/// <param name="Compared">False when it couldn't be compared; <paramref name="Problem"/> says why.</param>
/// <param name="ExpectedOmitted">Free seats that should be omitted (reserved slots, and seats the composition doesn't use).</param>
/// <param name="ActualOmitted">Free seats the listing omits.</param>
public sealed record ListingComparison(
    bool Compared,
    string? Problem,
    IReadOnlyList<SeatMismatch> Mismatches,
    int ExpectedOmitted,
    int ActualOmitted)
{
    public bool Matches => this.Compared && this.Mismatches.Count == 0;

    /// <summary>
    /// The same, but for the seats of those a sync recorded who left: pfsear.ch has their slot for the job they played,
    /// and the game opened the seat for the jobs it took before.
    /// </summary>
    public bool MatchesButForLeavers => this.Compared && this.Mismatches.All(IsLeavers);

    /// <summary>Whether a free seat only differs as someone a sync recorded left it: it takes their slot's jobs, and more.</summary>
    public static bool IsLeavers(SeatMismatch mismatch)
        => mismatch is { Kind: ChangeKind.JobsDiffer, Slot.StaleOccupant: not null } && (mismatch.Actual & mismatch.Expected) == mismatch.Expected;

    public static ListingComparison NotCompared(string problem) => new(false, problem, [], 0, 0);

    /// <summary>The differences as what the listing's owner changes.</summary>
    public IReadOnlyList<PendingChange> ForOwner() => this.Changes(member: false);

    /// <summary>The differences as what a member asks the party leader to change.</summary>
    public IReadOnlyList<PendingChange> ForMember() => this.Changes(member: true);

    private IReadOnlyList<PendingChange> Changes(bool member)
    {
        var changes = new List<PendingChange>();
        var seen = new Dictionary<string, int>();
        foreach (var mismatch in this.Mismatches)
        {
            var key = string.Join("|", mismatch.Kind, Hex(mismatch.Expected), Hex(mismatch.Actual), mismatch.Slot?.Position.ToString(CultureInfo.InvariantCulture) ?? "");
            seen[key] = seen.TryGetValue(key, out var n) ? n + 1 : 1;
            changes.Add(new PendingChange(mismatch.Slot?.Position ?? -1, mismatch.Kind, true, member ? AskLeader(mismatch) : ForOwner(mismatch), $"{key}#{seen[key]}"));
        }

        return changes;
    }

    private static string ForOwner(SeatMismatch m)
    {
        string Lead(string sentence) => m.Slot?.Lead(sentence) ?? DesiredSlot.Sentence(sentence);
        return m.Kind switch
        {
            ChangeKind.JobsDiffer => Lead($"open for {PartyFinderSlotMask.Describe(m.Expected!.Value)}{LetIn(m)}, but the listing's seat takes {PartyFinderSlotMask.Describe(m.Actual!.Value)}"),
            ChangeKind.SeatToOpen => Lead($"open for {PartyFinderSlotMask.Describe(m.Expected!.Value)}{LetIn(m)}, but the listing omits that seat"),
            _ when m.Slot != null => Lead($"omit the seat {m.Slot.ReservedFor}{(m.Slot.MemberName != null ? $" ({m.Slot.MemberJob})" : "")}, who isn't in the party yet; the listing has {ListingDiff.SeatName(m.Actual!.Value)} instead"),
            _ => $"The listing has {ListingDiff.SeatName(m.Actual!.Value)} that no open slot needs: omit it",
        };
    }

    /// <summary>", for Solan Ambry@Shiva to join", for a reserved seat opened for its member.</summary>
    private static string LetIn(SeatMismatch m)
        => m.Slot is { IsLetIn: true } s ? $", for {s.Member} to join" : "";

    private static string AskLeader(SeatMismatch m)
    {
        var slot = m.Slot is { Label: { } label } ? $" ({label})" : "";
        return m.Kind switch
        {
            ChangeKind.JobsDiffer => $"Ask the party leader to change {ListingDiff.SeatName(m.Actual!.Value)} to take {PartyFinderSlotMask.Describe(m.Expected!.Value)}{slot}",
            ChangeKind.SeatToOpen => $"Ask the party leader to open a seat for {PartyFinderSlotMask.Describe(m.Expected!.Value)}{slot}",
            _ when m.Slot != null => $"Ask the party leader to omit {ListingDiff.SeatName(m.Actual!.Value)} ({m.Slot.ReservedFor}, who isn't in the party yet)",
            _ => $"Ask the party leader to omit {ListingDiff.SeatName(m.Actual!.Value)}: the recruitment has no open slot for it",
        };
    }

    private static string Hex(ulong? mask) => mask?.ToString("X", CultureInfo.InvariantCulture) ?? "-";
}

/// <summary>
/// Compares the party's listing, as the game or a member's source shows it, with the seats the recruitment needs
/// (<see cref="SeatLayoutPlanner"/>'s plan for it).
/// </summary>
/// <remarks>
/// Occupied seats are the game's (locked to their member) and aren't compared. The game reorders open seats and moves
/// omitted ones last, so the free seats are compared as a multiset of masks, with omitted seats counted separately.
/// Base classes and limited jobs are ignored: a pfsear.ch slot can't take them.
/// </remarks>
public static class ListingDiff
{
    /// <param name="seats">The listing's seats, in order (its seat count is the listing's).</param>
    /// <param name="partySize">Members in the party, the local player included.</param>
    public static ListingComparison Compare(IReadOnlyList<DesiredSlot> desired, IReadOnlyList<LiveSeat> seats, int partySize)
    {
        var occupiedCount = seats.Count(s => s.Occupied);
        if (occupiedCount != partySize)
        {
            return ListingComparison.NotCompared(
                $"The listing seats {occupiedCount} people but the party has {partySize}: someone is joining or leaving, or the data is out of date.");
        }

        var plan = SeatLayoutPlanner.Plan(desired, seats.Count, seats.Select(s => s.Occupied).ToList(), partySize);
        if (!plan.IsValid)
        {
            return ListingComparison.NotCompared(string.Join(" ", plan.Errors));
        }

        var bySlot = desired.ToDictionary(d => d.Position);
        var plannedFree = plan.Seats.Where(s => s.Mask != null).ToList();
        var missing = plannedFree.Where(s => s.Mask != PartyFinderSlotMask.Omitted).ToList();
        var reserved = plannedFree.Where(s => s.Mask == PartyFinderSlotMask.Omitted && s.Position != null).Select(s => bySlot[s.Position!.Value]).ToList();
        var unusedOmitted = plannedFree.Count(s => s.Mask == PartyFinderSlotMask.Omitted && s.Position == null);

        var free = seats.Where(s => !s.Occupied).ToList();
        var extra = free.Where(s => s.Mask != PartyFinderSlotMask.Omitted).Select(s => PartyFinderSlotMask.WithoutBaseClasses(s.Mask)).ToList();

        // Same masks match, whatever seat they're in. A reserved member's seat in a private listing may take more than
        // their job: only those with the password join, so a tank seat does for a DRK.
        foreach (var seat in missing.ToList())
        {
            var wanted = seat.Mask!.Value;
            var letIn = bySlot[seat.Position!.Value].IsLetIn;
            var index = extra.FindIndex(mask => mask == wanted || (letIn && (mask & wanted) == wanted));
            if (index >= 0)
            {
                extra.RemoveAt(index);
                missing.Remove(seat);
            }
        }

        var mismatches = new List<SeatMismatch>();

        // A seat open for other jobs: pair each slot with the listing's seat that shares the most jobs with it.
        foreach (var seat in missing.ToList())
        {
            if (extra.Count == 0)
            {
                break;
            }

            var best = extra.OrderByDescending(mask => BitOperations.PopCount(mask & seat.Mask!.Value)).First();
            extra.Remove(best);
            missing.Remove(seat);
            mismatches.Add(new SeatMismatch(seat.Mask, best, bySlot[seat.Position!.Value]));
        }

        mismatches.AddRange(missing.Select(seat => new SeatMismatch(seat.Mask, null, bySlot[seat.Position!.Value])));

        // Open seats that should be omitted: say which reservation each is for when that's clear (a seat still open for
        // the reserved slot's jobs, or every seat to omit is a reservation).
        var unattributed = reserved.ToList();
        foreach (var mask in extra)
        {
            var forSlot = unattributed.FirstOrDefault(r => PartyFinderSlotMask.ForJobs(r.AcceptedJobs) == mask)
                          ?? (unusedOmitted == 0 ? unattributed.FirstOrDefault() : null);
            if (forSlot != null)
            {
                unattributed.Remove(forSlot);
            }

            mismatches.Add(new SeatMismatch(null, mask, forSlot));
        }

        return new ListingComparison(
            true,
            null,
            mismatches,
            plannedFree.Count(s => s.Mask == PartyFinderSlotMask.Omitted),
            free.Count(s => s.Mask == PartyFinderSlotMask.Omitted));
    }

    /// <summary>With no listing up: posting one sets every slot as listed.</summary>
    public static IReadOnlyList<PendingChange> WithoutListing(IReadOnlyList<DesiredSlot> desired)
        => desired.OrderBy(s => s.Position)
            .Select(slot => new PendingChange(slot.Position, ChangeKind.NotPosted, true, slot.Lead(slot.Describe()),
                string.Join("|", ChangeKind.NotPosted, slot.Position, slot.Kind, slot.Mask.ToString("X", CultureInfo.InvariantCulture))))
            .ToList();

    /// <summary>The seats of a listing read from the game (the owner's own, or the party's criteria): occupied when a party member sits there.</summary>
    /// <param name="partyContentIds">The party's content ids; ids not among them (someone who left) count as free. Empty: any id counts.</param>
    public static IReadOnlyList<LiveSeat> SeatsOf(IEnumerable<ListingSeat> seats, IReadOnlyCollection<ulong> partyContentIds)
        => seats.OrderBy(s => s.Index)
            .Select(s => new LiveSeat(s.Mask, s.MemberContentId != 0 && (partyContentIds.Count == 0 || partyContentIds.Contains(s.MemberContentId))))
            .ToList();

    /// <summary>
    /// Whether a seat is still someone's who left: the game doesn't say which jobs it's open for until the Party Finder is opened.
    /// </summary>
    public static bool HasLeaver(IEnumerable<ListingSeat> seats, IReadOnlyCollection<ulong> partyContentIds)
        => seats.Any(s => s.MemberContentId != 0 && !partyContentIds.Contains(s.MemberContentId));

    /// <summary>
    /// The seats of a listing as the Party Finder showed it: filled seats (a job present) are occupied; seats beyond the
    /// ones shown are omitted, up to the duty's party size (8 when unknown).
    /// </summary>
    public static IReadOnlyList<LiveSeat> SeatsOf(CapturedListing listing)
    {
        var seats = listing.ShownSeats().Select(s => new LiveSeat(s.Mask, s.IsFilled)).ToList();
        var total = Math.Max(listing.PartySize ?? SeatLayoutPlanner.MaxSeats, seats.Count);
        while (seats.Count < total)
        {
            seats.Add(new LiveSeat(PartyFinderSlotMask.Omitted, false));
        }

        return seats;
    }

    /// <summary>"a tank seat" when the mask takes every job of one role, else "a seat open for WHM/AST".</summary>
    public static string SeatName(ulong mask)
    {
        var tokens = JobIconSet.For(PartyFinderSlotMask.Decode(mask));
        return tokens is [{ Role: not null }]
            ? $"a {SlotNames.Of(PartyFinderSlotMask.Decode(mask))} seat"
            : $"a seat open for {PartyFinderSlotMask.Describe(mask)}";
    }
}
