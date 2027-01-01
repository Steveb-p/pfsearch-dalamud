using System;
using System.Numerics;
using PfSearch.Core.Jobs;
using PfSearch.Core.Model;

namespace PfSearch.Core.Drafting;

/// <summary>
/// The job a seated member holds their seat with: the job the party's listing records for that seat (what they joined
/// as), falling back to their current job only when the seat records none, or something that isn't a single job.
/// People switch jobs after joining; the listing still says what they joined as.
/// </summary>
/// <param name="Job">The job code to use, or null when neither names a job.</param>
/// <param name="FromListing">The seat recorded it (false: it's the member's current job).</param>
/// <param name="CurrentJob">The member's current job, for showing a difference.</param>
/// <param name="Chosen">It's their <see cref="SeatedMember.ChosenJob"/>, which goes before both.</param>
public sealed record SeatJob(string? Job, bool FromListing, string? CurrentJob, bool Chosen = false)
{
    /// <summary>From an occupied seat's mask, which the game sets to the member's job: used when it names exactly one job.</summary>
    public static SeatJob FromMask(SeatedMember member, ulong seatMask)
    {
        if (OfChoice(member) is { } chosen)
        {
            return chosen;
        }

        var single = seatMask != 0 && BitOperations.PopCount(seatMask) == 1
                     && JobCatalog.TryGetBySlotBit(BitOperations.TrailingZeroCount(seatMask), out var job)
            ? job.Code
            : null;
        return single != null ? new SeatJob(single, true, member.JobCode) : new SeatJob(member.JobCode, false, member.JobCode);
    }

    /// <summary>From a listing's "job present" for the seat (a ClassJob row id, 0 for none).</summary>
    public static SeatJob FromClassJob(SeatedMember member, uint classJobId)
        => OfChoice(member)
           ?? (JobCatalog.CodeForClassJobId(classJobId) is { } code
               ? new SeatJob(code, true, member.JobCode)
               : new SeatJob(member.JobCode, false, member.JobCode));

    /// <summary>The member's current job, when the data records no seat job at all.</summary>
    public static SeatJob Current(SeatedMember member) => OfChoice(member) ?? new(member.JobCode, false, member.JobCode);

    private static SeatJob? OfChoice(SeatedMember member)
        => member.ChosenJob != null ? new SeatJob(member.ChosenJob, false, member.JobCode, Chosen: true) : null;

    /// <summary>"SGE (listing)", "registered SGE, now on WHM", or "SGE (current job)".</summary>
    public string Describe()
    {
        var job = this.Job ?? "a non-combat job";
        if (this.Chosen)
        {
            return $"{job} (picked)";
        }

        if (!this.FromListing)
        {
            return $"{job} (current job)";
        }

        return this.CurrentJob == null || string.Equals(this.CurrentJob, this.Job, StringComparison.OrdinalIgnoreCase)
            ? $"{job} (listing)"
            : $"registered {job}, now on {this.CurrentJob}";
    }

    /// <summary>The seat's job as a pfsear.ch occupant, or null (with why) when it isn't one a pfsear.ch slot can take.</summary>
    public Occupant? ToOccupant(SeatedMember member, out string problem)
    {
        if (JobCatalog.TryGetByCode(this.Job, out var job) && job.IsPfSearchJob)
        {
            problem = "";
            return new Occupant(member.Name, member.World, job.Code);
        }

        problem = this.FromListing
            ? $"{member.NameWithWorld} is registered in the listing as {this.Job}, which a pfsear.ch slot can't take."
            : $"{member.NameWithWorld} is on {this.Job ?? "a non-combat job"}, which a pfsear.ch slot can't take. Pick the job they'll play, or ask them to switch.";
        return null;
    }
}
