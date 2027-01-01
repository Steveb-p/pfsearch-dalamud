using System;
using System.Collections.Generic;
using System.Linq;
using PfSearch.Core.Jobs;

namespace PfSearch.Core.Drafting;

/// <summary>A slot to hold for the rest of a party: a seat of the standard setup the listing leaves out, or any seat of a planned one.</summary>
/// <param name="Standard">The standard position it stands for (MT … R2), to describe it, or another key when it stands for none; not sent as its position.</param>
/// <param name="Jobs">The position's jobs, in pfsear.ch order.</param>
public sealed record HeldDraftSlot(string Standard, IReadOnlyList<string> Jobs)
{
    /// <summary>"a tank", "a pure healer (WHM/AST)", …</summary>
    public string Describe() => Kind(this.Standard).Singular;

    /// <summary>The role name the standard position goes by, alone and counted.</summary>
    internal static (string Singular, string Plural) Kind(string standard) => standard switch
    {
        Positions.MT or Positions.OT => ("a tank", "tanks"),
        Positions.H1 => ("a pure healer", "pure healers"),
        Positions.H2 => ("a shield healer", "shield healers"),
        Positions.M1 or Positions.M2 => ("a melee", "melee"),
        Positions.R1 => ("a physical ranged", "physical ranged"),
        Positions.R2 => ("a caster", "casters"),
        _ when standard.StartsWith(PartyMakeup.Tank, StringComparison.Ordinal) => ("a tank", "tanks"),
        _ when standard.StartsWith(PartyMakeup.Healer, StringComparison.Ordinal) => ("a healer", "healers"),
        _ when standard.StartsWith(PartyMakeup.AnyDps, StringComparison.Ordinal) => ("a DPS", "DPS"),
        _ => ("a seat", "seats"),
    };
}

/// <summary>
/// The seats of the standard 8-player setup (two tanks, a pure and a shield healer, two melee, a physical ranged and a
/// caster) that a listing leaves out, to offer holding them for the rest of a party that isn't online yet.
/// </summary>
public static class StandardHolds
{
    /// <summary>
    /// Gives each slot a standard position: first one whose jobs include all of the slot's (fewest jobs first), then
    /// for the rest the first left that takes one of its jobs. Returns the positions left, in the standard order;
    /// none for any other party size, a full party, or a slot no position is left for.
    /// </summary>
    /// <param name="slots">The jobs of each slot the recruitment has already: the leader's, the open seats', the members'.</param>
    /// <param name="partySize">The listing's seat count.</param>
    public static IReadOnlyList<HeldDraftSlot> Missing(IReadOnlyList<IReadOnlyList<string>> slots, int? partySize)
    {
        if (partySize != Positions.All.Count || slots.Count >= Positions.All.Count || slots.Any(s => s.Count == 0))
        {
            return [];
        }

        var free = Positions.All.ToList();
        var placed = new HashSet<int>();
        foreach (var (jobs, index) in slots.Select((jobs, index) => (jobs, index)).OrderBy(s => s.jobs.Count))
        {
            var position = free.FirstOrDefault(p => jobs.All(job => Positions.JobsOf(p).Contains(job, StringComparer.OrdinalIgnoreCase)));
            if (position != null)
            {
                free.Remove(position);
                placed.Add(index);
            }
        }

        for (var i = 0; i < slots.Count; i++)
        {
            if (placed.Contains(i))
            {
                continue;
            }

            var position = free.FirstOrDefault(p => slots[i].Any(job => Positions.JobsOf(p).Contains(job, StringComparer.OrdinalIgnoreCase)));
            if (position == null)
            {
                return [];
            }

            free.Remove(position);
        }

        return free.Select(p => new HeldDraftSlot(p, Positions.JobsOf(p))).ToList();
    }

    /// <summary>"2 tanks, a pure healer and a caster", in the standard order.</summary>
    public static string Describe(IReadOnlyList<HeldDraftSlot> held)
    {
        var parts = held.GroupBy(h => HeldDraftSlot.Kind(h.Standard))
            .Select(g => g.Count() == 1 ? g.Key.Singular : $"{g.Count()} {g.Key.Plural}")
            .ToList();
        return parts.Count <= 1 ? string.Concat(parts) : $"{string.Join(", ", parts.Take(parts.Count - 1))} and {parts[^1]}";
    }
}
