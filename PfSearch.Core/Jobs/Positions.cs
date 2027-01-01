using System;
using System.Collections.Generic;
using System.Linq;

namespace PfSearch.Core.Jobs;

/// <summary>
/// The eight party positions a slot can be labelled with on pfsear.ch, and the plugin's guessing rule for what it
/// reads from the game (docs/plugin-api.md, "Position").
/// </summary>
public static class Positions
{
    public const string MT = "MT";
    public const string OT = "OT";
    public const string H1 = "H1";
    public const string H2 = "H2";
    public const string M1 = "M1";
    public const string M2 = "M2";
    public const string R1 = "R1";
    public const string R2 = "R2";

    /// <summary>In the standard setup's order.</summary>
    public static IReadOnlyList<string> All { get; } = [MT, OT, H1, H2, M1, M2, R1, R2];

    private static readonly string[] Tanks = ["PLD", "WAR", "DRK", "GNB"];
    private static readonly string[] Melee = ["MNK", "DRG", "NIN", "SAM", "RPR", "VPR"];

    /// <summary>The jobs each position takes: MT/OT tanks, H1 pure healers (WHM/AST), H2 shield healers (SCH/SGE),
    /// M1/M2 melee, R1 physical ranged (BRD/MCH/DNC), R2 casters (BLM/SMN/RDM/PCT).</summary>
    public static IReadOnlyList<string> JobsOf(string position) => position switch
    {
        MT or OT => Tanks,
        H1 => ["WHM", "AST"],
        H2 => ["SCH", "SGE"],
        M1 or M2 => Melee,
        R1 => ["BRD", "MCH", "DNC"],
        R2 => ["BLM", "SMN", "RDM", "PCT"],
        _ => throw new ArgumentException($"Unknown position '{position}'.", nameof(position)),
    };

    public static bool IsPosition(string? label) => label != null && All.Contains(label);

    /// <summary>
    /// The positions a slot's jobs can stand for by convention: H1 pure healer, H2 shield healer, R1 physical ranged,
    /// R2 caster. MT/OT and M1/M2 are never guessed: which tank is MT, or which melee is M1, is the party's call, not
    /// the job's. All of them are only a default the leader can change.
    /// </summary>
    public static IReadOnlyList<string> Guessable { get; } = [H1, H2, R1, R2];

    /// <summary>
    /// Guesses a position for each slot, in order: the first of <see cref="Guessable"/> not used yet whose jobs include
    /// all of the slot's jobs, or none (tanks, melee, a slot taking every healer). Only for an 8-seat party; any other
    /// size gets no positions.
    /// </summary>
    /// <param name="slots">Each slot's jobs, in the order they're sent.</param>
    /// <param name="partySize">Seats in the party (8 for a full party), or null when unknown.</param>
    public static IReadOnlyList<string?> Guess(IReadOnlyList<IReadOnlyList<string>> slots, int? partySize)
    {
        var labels = new string?[slots.Count];
        if (partySize != 8)
        {
            return labels;
        }

        var used = new HashSet<string>();
        for (var i = 0; i < slots.Count; i++)
        {
            var jobs = slots[i];
            if (jobs.Count == 0)
            {
                continue;
            }

            var position = Guessable.FirstOrDefault(p => !used.Contains(p)
                                                   && jobs.All(job => JobsOf(p).Contains(job, StringComparer.OrdinalIgnoreCase)));
            if (position != null)
            {
                used.Add(position);
                labels[i] = position;
            }
        }

        return labels;
    }
}
