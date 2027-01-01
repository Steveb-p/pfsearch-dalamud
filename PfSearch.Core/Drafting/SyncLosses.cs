using System;
using System.Collections.Generic;
using System.Linq;
using PfSearch.Core.Jobs;
using PfSearch.Core.Model;

namespace PfSearch.Core.Drafting;

/// <summary>An open slot a sync would take away, though nobody in the party took it.</summary>
/// <param name="Becomes">The jobs of the open slot there'd be instead, or null when it'd just go.</param>
/// <param name="Applicants">Who asked for it, and would be left waiting without a slot.</param>
public sealed record LostSlot(Slot Slot, IReadOnlyList<string>? Becomes, IReadOnlyList<Registration> Applicants)
{
    /// <summary>
    /// "R2 would take BLM/SMN/RDM instead of BLM/SMN/RDM/PCT", "H2 (SCH/SGE) would be replaced by a slot for
    /// PLD/WAR/DRK/GNB", or "H2 (SCH/SGE) would be removed".
    /// </summary>
    public string Describe()
        => this.Becomes == null
            ? $"{Reconciliation.DesiredSlot.Sentence(this.Slot.Name)} ({PartyFinderSlotMask.DescribeCodes(this.Slot.AcceptedJobs)}) would be removed"
            : !this.Becomes.Any(this.Slot.Takes)
            ? $"{Reconciliation.DesiredSlot.Sentence(this.Slot.Name)} ({PartyFinderSlotMask.DescribeCodes(this.Slot.AcceptedJobs)}) would be replaced by a slot for {PartyFinderSlotMask.DescribeCodes(this.Becomes)}"
            : $"{Reconciliation.DesiredSlot.Sentence(this.Slot.Name)} would take {PartyFinderSlotMask.DescribeCodes(this.Becomes)} instead of {PartyFinderSlotMask.DescribeCodes(this.Slot.AcceptedJobs)}";
}

/// <summary>
/// What a sync would take away from the recruitment beyond bringing in who joined: pfsear.ch keeps an open slot only when
/// a seat takes exactly its jobs, and drops the rest, their applicants left without one. Follows how pfsear.ch matches the seats.
/// </summary>
public static class SyncLosses
{
    /// <param name="seats">The seats about to be sent, in order.</param>
    public static IReadOnlyList<LostSlot> Of(Recruitment recruitment, IReadOnlyList<SyncSeat> seats)
    {
        var claimed = new HashSet<Slot>(ReferenceEqualityComparer.Instance);
        var seated = new HashSet<Registration>(ReferenceEqualityComparer.Instance);
        var joined = new List<string>();
        var opened = new List<IReadOnlyList<string>>();
        foreach (var seat in seats)
        {
            if (seat.Occupant is { } occupant)
            {
                var registration = RegistrationOf(recruitment, occupant, seated);
                var slot = registration != null ? SlotOf(recruitment, registration, claimed) : OccupiedSlot(recruitment, occupant, claimed);
                if (registration != null)
                {
                    seated.Add(registration);
                }

                if (slot != null)
                {
                    claimed.Add(slot);
                }
                else
                {
                    joined.Add(occupant.Job);
                }

                continue;
            }

            var free = recruitment.Slots.Where(s => !claimed.Contains(s) && !s.IsTaken && SameJobs(s.AcceptedJobs, seat.Jobs))
                .OrderByDescending(s => recruitment.Registrations.Any(r => r.IsPending && r.Position == s.Position))
                .FirstOrDefault();
            if (free != null)
            {
                claimed.Add(free);
            }
            else
            {
                opened.Add(seat.Jobs);
            }
        }

        var lost = recruitment.Slots.Where(s => !s.IsTaken && !claimed.Contains(s)).ToList();

        // Whoever joined took one of them, the one for the fewest jobs that takes theirs.
        foreach (var job in joined)
        {
            if (lost.Where(s => s.Takes(job)).MinBy(s => s.AcceptedJobs.Count) is { } taken)
            {
                lost.Remove(taken);
            }
        }

        // Slots that keep some of their jobs first, so that one for others is only told of as replacing what's left.
        var becomes = new Dictionary<Slot, IReadOnlyList<string>>(ReferenceEqualityComparer.Instance);
        foreach (var slot in lost)
        {
            if (opened.Where(jobs => jobs.Any(slot.Takes)).MaxBy(jobs => jobs.Count(slot.Takes)) is { } kept)
            {
                becomes[slot] = kept;
                opened.Remove(kept);
            }
        }

        foreach (var (slot, jobs) in lost.Where(s => !becomes.ContainsKey(s)).Zip(opened).ToList())
        {
            becomes[slot] = jobs;
        }

        return lost.Select(slot => new LostSlot(
            slot,
            becomes.GetValueOrDefault(slot),
            recruitment.Registrations.Where(r => r.IsPending && r.Position == slot.Position && !seated.Contains(r)).ToList())).ToList();
    }

    /// <summary>Whether the two are about the same slots, changed the same way, with the same applicants.</summary>
    public static bool Same(IReadOnlyList<LostSlot> one, IReadOnlyList<LostSlot> other) => one.Select(Key).SequenceEqual(other.Select(Key));

    private static string Key(LostSlot lost) => $"{lost.Slot.Position}|{lost.Describe()}|{string.Join(",", lost.Applicants.Select(a => a.Id))}";

    private static Registration? RegistrationOf(Recruitment recruitment, Occupant occupant, HashSet<Registration> seated)
        => recruitment.Registrations.Where(r => (r.IsAccepted || r.IsPending) && !seated.Contains(r) && Is(occupant, r.Character.Name, r.Character.World))
            .OrderByDescending(r => r.IsAccepted)
            .FirstOrDefault();

    private static Slot? SlotOf(Recruitment recruitment, Registration registration, HashSet<Slot> claimed)
        => registration.IsAccepted
            ? recruitment.Slots.FirstOrDefault(s => s.Accepted?.Id == registration.Id) ?? recruitment.GetSlot(registration.Position)
            : recruitment.GetSlot(registration.Position) is { IsTaken: false } own && !claimed.Contains(own) ? own : null;

    private static Slot? OccupiedSlot(Recruitment recruitment, Occupant seat, HashSet<Slot> claimed)
    {
        var left = recruitment.Slots.Where(s => s.Occupant != null && !claimed.Contains(s)).ToList();
        return left.FirstOrDefault(s => s.Occupant!.IsNamed && Is(seat, s.Occupant.Name!, s.Occupant.World!)
                                        && (s.Occupant.Held || (s.Occupant.Plays(seat.Job) && SameJobs(s.AcceptedJobs, s.Occupant.Jobs))))
               ?? left.FirstOrDefault(s => s.Occupant is { Held: true, Name: { } name, World: null } && Same(name, seat.Name))
               ?? left.FirstOrDefault(s => s.Occupant is { Held: true, Name: null } held && held.Plays(seat.Job));
    }

    private static bool Is(Occupant occupant, string name, string world) => Same(occupant.Name, name) && Same(occupant.World, world);

    private static bool Same(string? one, string? other) => one != null && other != null && string.Equals(one.Trim(), other.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool SameJobs(IEnumerable<string> one, IEnumerable<string> other) => one.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(other);
}
