using System;
using System.Collections.Generic;
using System.Linq;
using PfSearch.Core.Model;

namespace PfSearch.Core.Reconciliation;

/// <summary>
/// A slot a leader held on pfsear.ch for someone who isn't in the party as pfsear.ch has them (under part of their name,
/// another world, or by job alone), and a party member pfsear.ch has no slot for who may be them. Recording it
/// (<c>POST /api/plugin/recruitment/held</c>) gives the hold the member's name and home world, so the plugin and a sync
/// both seat them there. Only once the leader says it's them.
/// </summary>
/// <param name="Label">The slot's position (<c>M2</c>), or null.</param>
/// <param name="Hold">Who it's held for, as pfsear.ch has them.</param>
/// <param name="Name">The party member's name.</param>
/// <param name="World">The party member's home world.</param>
/// <param name="Likely">The member's name fits the one it's held under (<see cref="HeldNames.Fits"/>), on its world if it has one.</param>
public sealed record HeldIdentity(int Position, string? Label, Occupant Hold, string Name, string World, bool Likely)
{
    /// <summary>Who it's held for: "Avis", "Corinna@Louisoix", "someone on PCT".</summary>
    public string HeldFor => this.Hold.NameWithWorld;

    /// <summary>The job it's held for: "SCH", or "SCH or SGE" for someone who'd swap.</summary>
    public string Job => Occupant.DescribeJobs(this.Hold.Jobs);

    /// <summary>The slot: "M2 (SCH or SGE)", or "a SCH or SGE slot".</summary>
    public string Slot => this.Label != null ? $"{this.Label} ({this.Job})" : $"a {this.Job} slot";

    public string NameWithWorld => $"{this.Name}@{this.World}";

    /// <summary>Stable identity, to remember the leader's "no".</summary>
    public string Key => $"{this.Position}|{this.HeldFor}|{this.NameWithWorld}".ToLowerInvariant();

    /// <summary>The reserved held slots that could be this party member, likely ones first.</summary>
    /// <param name="slots">The reconciler's slots: the reserved held ones are candidates.</param>
    public static IReadOnlyList<HeldIdentity> Candidates(string name, string world, IEnumerable<DesiredSlot> slots)
        => slots
            .Where(s => s is { Kind: SlotKind.Reserved, IsOccupant: true })
            .Select(s => new HeldIdentity(s.Position, s.Label, new Occupant(s.MemberName, s.MemberWorld, s.MemberJob!, Held: true, FlexJobs: s.MemberFlexJobs), name, world, IsLikely(s, name, world)))
            .OrderByDescending(i => i.Likely)
            .ThenBy(i => i.Position)
            .ToList();

    private static bool IsLikely(DesiredSlot held, string name, string world)
        => held.MemberName is { } heldName
           && HeldNames.Fits(heldName, name)
           && (held.MemberWorld == null
               || string.Equals(held.MemberWorld.Trim(), world.Trim(), StringComparison.OrdinalIgnoreCase)
               || string.Equals(heldName.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase));
}

public static class HeldNames
{
    /// <summary>
    /// Whether a character's name fits one a slot is held under: each of its words starts the character's word in the
    /// same place ("Avis" or "A. Nim" for "Avis Nim"), or its one word starts either of theirs ("Nim").
    /// </summary>
    public static bool Fits(string held, string name)
    {
        var heldWords = Words(held);
        var words = Words(name);
        if (heldWords.Length == 0 || heldWords.Length > words.Length)
        {
            return false;
        }

        return heldWords.Length == 1
            ? words.Any(w => w.StartsWith(heldWords[0], StringComparison.Ordinal))
            : heldWords.Select((h, i) => words[i].StartsWith(h, StringComparison.Ordinal)).All(fits => fits);
    }

    private static string[] Words(string name)
        => name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.TrimEnd('.').ToLowerInvariant())
            .Where(w => w.Length > 0)
            .ToArray();
}
