using System;
using System.Collections.Generic;
using System.Linq;

namespace PfSearch.Core.Jobs;

/// <summary>What to call a slot or seat without a position: by what it takes, since players don't know them by number.</summary>
public static class SlotNames
{
    private const int MostJobsListed = 4;

    private static readonly (string Name, string[] Jobs)[] Groups =
    [
        ("melee", ["MNK", "DRG", "NIN", "SAM", "RPR", "VPR"]),
        ("physical ranged", ["BRD", "MCH", "DNC"]),
        ("caster", ["BLM", "SMN", "RDM", "PCT"]),
    ];

    /// <summary>"healer" or "melee" when it takes exactly those jobs, "DPS" for a longer mix of them, else the jobs: "SCH/SGE".</summary>
    public static string Of(IReadOnlyList<string> jobs)
    {
        if (JobIconSet.For(jobs) is [{ Role: { } role }])
        {
            return role == PartyRole.Dps ? "DPS" : JobIconSet.RoleLabel(role).ToLowerInvariant();
        }

        if (Groups.FirstOrDefault(g => jobs.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(g.Jobs)).Name is { } group)
        {
            return group;
        }

        var dps = JobIconSet.JobsOf(PartyRole.Dps);
        if (jobs.Count > MostJobsListed && jobs.All(j => dps.Contains(j, StringComparer.OrdinalIgnoreCase)))
        {
            return "DPS";
        }

        return jobs.Count == 0 ? "no-job" : string.Join("/", jobs);
    }
}
