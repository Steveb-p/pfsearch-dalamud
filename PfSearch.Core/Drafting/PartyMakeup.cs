using System;
using System.Collections.Generic;
using System.Linq;
using PfSearch.Core.Jobs;

namespace PfSearch.Core.Drafting;

/// <summary>How many of each role a duty's party has, as the game has it: none of any where it doesn't say.</summary>
public sealed record PartyMakeup(int Members, int Tanks, int Healers, int Dps)
{
    // What its seats' keys start with.
    internal const string Tank = "tank";
    internal const string Healer = "healer";
    internal const string AnyDps = "dps";

    /// <summary>A full party of two tanks, two healers and four DPS.</summary>
    public static PartyMakeup Full { get; } = new(8, 2, 2, 4);

    public bool IsStandard => this == Full;

    /// <summary>
    /// The seats to plan for: the standard positions for a full party, else one for each role, and any job where the
    /// game doesn't say.
    /// </summary>
    public IReadOnlyList<HeldDraftSlot> Seats()
    {
        if (this.IsStandard)
        {
            return Positions.All.Select(p => new HeldDraftSlot(p, Positions.JobsOf(p))).ToList();
        }

        var any = Math.Max(0, this.Members - this.Tanks - this.Healers - this.Dps);
        return [
            .. Seats(Tank, this.Tanks, JobIconSet.JobsOf(PartyRole.Tank)),
            .. Seats(Healer, this.Healers, JobIconSet.JobsOf(PartyRole.Healer)),
            .. Seats(AnyDps, this.Dps, JobIconSet.JobsOf(PartyRole.Dps)),
            .. Seats("any", any, JobCatalog.PfSearchJobCodes),
        ];
    }

    private static IEnumerable<HeldDraftSlot> Seats(string key, int count, IEnumerable<string> jobs)
    {
        var codes = JobCatalog.PfSearchJobCodes.Where(jobs.Contains).ToList();
        return Enumerable.Range(1, count).Select(i => new HeldDraftSlot($"{key} {i}", codes));
    }
}
