using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Tenebris.Core.Jobs;

namespace Tenebris.Core.Reconciliation;

public enum ChangeKind
{
    /// <summary>Nothing applied for this recruitment yet (or no listing up): the whole listing needs posting.</summary>
    NotYetApplied,

    /// <summary>An accepted member isn't in the party: omit their slot so a random can't take it.</summary>
    Reserve,

    /// <summary>A reserved slot should take players again (the reserved member joined, or the reservation was released).</summary>
    Reopen,

    /// <summary>The slot's accepted jobs changed in tenebris.</summary>
    ChangeJobs,

    /// <summary>A member who held the slot left the party.</summary>
    MemberLeft,

    /// <summary>The recruitment gained a slot.</summary>
    SlotAdded,

    /// <summary>The recruitment lost a slot.</summary>
    SlotRemoved,

    /// <summary>Someone joined into an open slot; the game already seated them. Nothing to do in the listing.</summary>
    MemberJoined,

    /// <summary>A still-omitted slot is now reserved for someone else. Nothing to do in the listing.</summary>
    ReservationChanged,
}

/// <param name="RequiresApply">Whether the listing has to be re-posted for this; false for bookkeeping-only changes.</param>
/// <param name="Key">Stable identity of this change, used to notify once per change.</param>
public sealed record PendingChange(int Position, ChangeKind Kind, bool RequiresApply, string Description, string Key);

/// <summary>
/// Compares the desired slots against the last applied state and lists what would change in the listing.
/// </summary>
public static class ListingDiff
{
    /// <param name="applied">
    /// The last applied state, or null when there's no live listing to compare against. A state recorded for another
    /// recruitment counts as none: it describes the previous one's listing.
    /// </param>
    public static IReadOnlyList<PendingChange> Compute(IReadOnlyList<DesiredSlot> desired, AppliedListingState? applied, int recruitmentId)
    {
        var changes = new List<PendingChange>();
        if (applied == null || applied.RecruitmentId != recruitmentId)
        {
            foreach (var slot in desired.OrderBy(s => s.Position))
            {
                changes.Add(Change(slot.Position, ChangeKind.NotYetApplied, true, slot.Describe(), Fingerprint(slot)));
            }

            return changes;
        }

        foreach (var slot in desired.OrderBy(s => s.Position))
        {
            var before = applied.SlotAt(slot.Position);
            if (before == null)
            {
                changes.Add(Change(slot.Position, ChangeKind.SlotAdded, true, $"new slot: {slot.Describe()}", Fingerprint(slot)));
                continue;
            }

            var change = Compare(before, slot);
            if (change != null)
            {
                changes.Add(change);
            }
        }

        foreach (var gone in applied.Slots.Where(a => desired.All(d => d.Position != a.Position)).OrderBy(a => a.Position))
        {
            changes.Add(Change(gone.Position, ChangeKind.SlotRemoved, true, "no longer in the composition: omit it", "removed"));
        }

        return changes;
    }

    /// <summary>
    /// True when every change is bookkeeping (someone joined into an open slot, a reservation moved to another
    /// member while the slot stays omitted). The caller can then take the desired state as the new applied state
    /// without touching the listing, so later changes are diffed against what the listing really looks like.
    /// </summary>
    public static bool CanAcknowledgeWithoutApply(IReadOnlyList<PendingChange> changes)
        => changes.Count > 0 && changes.All(c => !c.RequiresApply);

    private static PendingChange? Compare(AppliedSlot before, DesiredSlot now)
    {
        var pos = now.Position;
        switch (before.Kind, now.Kind)
        {
            case (SlotKind.Open, SlotKind.Open):
                return before.Mask == now.Mask
                    ? null
                    : Change(pos, ChangeKind.ChangeJobs, true,
                        $"accepted jobs changed: {PartyFinderSlotMask.Describe(before.Mask)} → {PartyFinderSlotMask.Describe(now.Mask)}",
                        Fingerprint(now));

            case (SlotKind.Open, SlotKind.Seated):
                // Joined through the listing into a slot that takes their job: the game has already seated them.
                return (before.Mask & now.Mask) != 0
                    ? Change(pos, ChangeKind.MemberJoined, false, $"{now.MemberNameWithWorld} joined ({now.MemberJob})", Fingerprint(now))
                    : Change(pos, ChangeKind.ChangeJobs, true,
                        $"{now.MemberNameWithWorld} ({now.MemberJob}) holds this slot, but it was open for {PartyFinderSlotMask.Describe(before.Mask)}",
                        Fingerprint(now));

            case (SlotKind.Open, SlotKind.Reserved):
                return Change(pos, ChangeKind.Reserve, true,
                    $"omit: reserved for {now.MemberNameWithWorld} ({now.MemberJob}), who isn't in the party yet", Fingerprint(now));

            case (SlotKind.Seated, SlotKind.Seated):
                return before.IsSameMember(now)
                    ? null
                    : Change(pos, ChangeKind.MemberJoined, false, $"now held by {now.MemberNameWithWorld} ({now.MemberJob})", Fingerprint(now));

            case (SlotKind.Seated, SlotKind.Open):
                return Change(pos, ChangeKind.MemberLeft, true,
                    $"{before.GetMemberNameWithWorld()} left: reopen for {PartyFinderSlotMask.DescribeCodes(now.AcceptedJobs)}", Fingerprint(now));

            case (SlotKind.Seated, SlotKind.Reserved):
                return Change(pos, ChangeKind.MemberLeft, true,
                    before.IsSameMember(now)
                        ? $"{now.MemberNameWithWorld} left the party: omit and keep it reserved for them"
                        : $"omit: reserved for {now.MemberNameWithWorld} ({now.MemberJob}), who isn't in the party yet",
                    Fingerprint(now));

            case (SlotKind.Reserved, SlotKind.Reserved):
                return before.IsSameMember(now)
                    ? null
                    : Change(pos, ChangeKind.ReservationChanged, false, $"still omitted, now reserved for {now.MemberNameWithWorld}", Fingerprint(now));

            case (SlotKind.Reserved, SlotKind.Seated):
                return Change(pos, ChangeKind.Reopen, true,
                    before.IsSameMember(now)
                        ? $"{now.MemberNameWithWorld} joined the party: reopen their slot"
                        : $"held by {now.MemberNameWithWorld}: reopen the slot reserved for {before.GetMemberNameWithWorld()}",
                    Fingerprint(now));

            case (SlotKind.Reserved, SlotKind.Open):
                return Change(pos, ChangeKind.Reopen, true,
                    $"reservation for {before.GetMemberNameWithWorld()} released: reopen for {PartyFinderSlotMask.DescribeCodes(now.AcceptedJobs)}",
                    Fingerprint(now));

            default:
                return null;
        }
    }

    private static PendingChange Change(int position, ChangeKind kind, bool requiresApply, string description, string fingerprint)
        => new(position, kind, requiresApply, $"Slot {Reconciler.Label(position)}: {description}",
            string.Join("|", position.ToString(CultureInfo.InvariantCulture), kind, fingerprint));

    private static string Fingerprint(DesiredSlot slot)
        => string.Join(":", slot.Kind, slot.Mask.ToString("X", CultureInfo.InvariantCulture), slot.MemberNameWithWorld ?? "");
}
