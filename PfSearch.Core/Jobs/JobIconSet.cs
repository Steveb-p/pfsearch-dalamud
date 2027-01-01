using System;
using System.Collections.Generic;
using System.Linq;

namespace PfSearch.Core.Jobs;

/// <summary>The three roles a Party Finder slot is usually described by.</summary>
public enum PartyRole
{
    Tank,
    Healer,
    Dps,
}

/// <summary>One icon of a slot's accepted jobs: a whole role, or a single job.</summary>
/// <param name="Role">Set for a role icon (the slot takes every level-capped job of it).</param>
/// <param name="Job">Set for a job icon.</param>
/// <param name="Label">What the icon stands for, for the tooltip ("Healer", "WHM").</param>
public sealed record IconToken(PartyRole? Role, JobInfo? Job, string Label)
{
    public bool IsRole => this.Role != null;
}

/// <summary>
/// Which icons describe a set of accepted jobs: a role icon for every role whose level-capped jobs are all accepted
/// (all four healers is "healer"), and job icons for the rest. Every job is the three role icons.
/// </summary>
public static class JobIconSet
{
    public static PartyRole RoleOf(JobInfo job) => job.Role switch
    {
        JobRole.Tank => PartyRole.Tank,
        JobRole.Healer => PartyRole.Healer,
        _ => PartyRole.Dps,
    };

    public static string RoleLabel(PartyRole role) => role switch
    {
        PartyRole.Tank => "Tank",
        PartyRole.Healer => "Healer",
        _ => "DPS",
    };

    /// <summary>The level-capped (pfsear.ch) jobs of a role, in pfsear.ch order.</summary>
    public static IReadOnlyList<string> JobsOf(PartyRole role)
        => JobCatalog.PfSearchJobCodes.Where(code => JobCatalog.TryGetByCode(code, out var job) && RoleOf(job) == role).ToList();

    /// <param name="codes">Accepted job codes (any order; duplicates and unknown codes allowed).</param>
    /// <returns>Tokens in tank, healer, DPS order; within a role, jobs in pfsear.ch order. Unknown codes come last, as labels only.</returns>
    public static IReadOnlyList<IconToken> For(IEnumerable<string> codes)
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unknown = new List<string>();
        foreach (var code in codes)
        {
            if (JobCatalog.TryGetByCode(code, out var job))
            {
                known.Add(job.Code);
            }
            else if (!unknown.Contains(code, StringComparer.OrdinalIgnoreCase))
            {
                unknown.Add(code);
            }
        }

        var tokens = new List<IconToken>();
        foreach (var role in new[] { PartyRole.Tank, PartyRole.Healer, PartyRole.Dps })
        {
            var roleJobs = JobsOf(role);
            if (roleJobs.All(known.Contains))
            {
                tokens.Add(new IconToken(role, null, RoleLabel(role)));
                continue;
            }

            foreach (var code in roleJobs.Where(known.Contains))
            {
                JobCatalog.TryGetByCode(code, out var job);
                tokens.Add(new IconToken(null, job, job.Code));
            }
        }

        // Accepted jobs that aren't level-capped (a base class, Blue Mage) can't come from pfsear.ch, but show them anyway.
        foreach (var code in known.Where(code => JobCatalog.TryGetByCode(code, out var job) && !job.IsPfSearchJob).OrderBy(code => JobCatalog.All.ToList().FindIndex(j => j.Code == code)))
        {
            JobCatalog.TryGetByCode(code, out var job);
            tokens.Add(new IconToken(null, job, job.Code));
        }

        tokens.AddRange(unknown.Select(code => new IconToken(null, null, code)));
        return tokens;
    }
}
