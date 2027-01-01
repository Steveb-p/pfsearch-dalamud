using System;
using System.Collections.Generic;
using System.Linq;
using PfSearch.Core.Jobs;
using PfSearch.Core.Model;
using PfSearch.Core.Reconciliation;

namespace PfSearch.Core.Drafting;

/// <summary>
/// The jobs a leader picked by hand for party members pfsear.ch doesn't have yet, such as someone sitting on a crafter:
/// they go before the listing's and the game's until a sync records them.
/// </summary>
public sealed class JobPicks
{
    private readonly Dictionary<string, string> jobs = [];
    private Guid? recruitment;

    public void Pick(string name, string world, string job) => this.jobs[Key(name, world)] = job;

    public void Clear() => this.jobs.Clear();

    /// <summary>Lets go of picks for another recruitment, of members pfsear.ch has recorded since, and of those who left.</summary>
    public void Prune(Recruitment current, IReadOnlyList<PartyMember> party)
    {
        if (this.recruitment != current.Id)
        {
            this.recruitment = current.Id;
            this.jobs.Clear();
        }

        var waiting = party.Where(m => JobSwap.RecordedJob(current, m.Name, m.World) == null).Select(m => Key(m.Name, m.World)).ToHashSet();
        foreach (var gone in this.jobs.Keys.Where(k => !waiting.Contains(k)).ToList())
        {
            this.jobs.Remove(gone);
        }
    }

    /// <summary>The jobs members' seats record ("Name@World" → job), with the picked ones over them.</summary>
    public IReadOnlyDictionary<string, string> Over(IReadOnlyDictionary<string, string>? seatJobs)
    {
        var merged = seatJobs?.ToDictionary(p => p.Key, p => p.Value) ?? [];
        foreach (var (member, job) in this.jobs)
        {
            merged[member] = job;
        }

        return merged;
    }

    /// <summary>
    /// The party to draft or sync, each member's job settled where the listing doesn't decide it: the one pfsear.ch has
    /// recorded, or the one picked for them.
    /// </summary>
    public IReadOnlyList<SeatedMember> Settle(IReadOnlyList<SeatedMember> party, Recruitment? open = null)
        => party.Select(m => m with
        {
            ChosenJob = (open != null ? JobSwap.RecordedJob(open, m.Name, m.World) : null) ?? this.jobs.GetValueOrDefault(Key(m.Name, m.World)),
        }).ToList();

    /// <summary>Whether pfsear.ch slots take the job: not for crafters, gatherers, base classes and limited jobs.</summary>
    public static bool IsUsable(string? job) => JobCatalog.TryGetByCode(job, out var info) && info.IsPfSearchJob;

    private static string Key(string name, string world) => $"{name}@{world}".ToLowerInvariant();
}
