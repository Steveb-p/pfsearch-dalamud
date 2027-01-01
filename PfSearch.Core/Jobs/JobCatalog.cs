using System;
using System.Collections.Generic;
using System.Linq;

namespace PfSearch.Core.Jobs;

public enum JobRole
{
    Tank,
    Healer,
    Melee,
    PhysicalRanged,
    Caster,
}

/// <param name="Code">Three-letter abbreviation (what pfsear.ch and the game's ClassJob.Abbreviation use).</param>
/// <param name="ClassJobId">Row id in the game's ClassJob sheet.</param>
/// <param name="SlotBit">Bit index in a Party Finder slot's accepted-jobs mask.</param>
/// <param name="IsPfSearchJob">Whether pfsear.ch slots may accept it (level-capped combat jobs only).</param>
public sealed record JobInfo(string Code, uint ClassJobId, int SlotBit, JobRole Role, bool IsPfSearchJob);

/// <summary>
/// Combat classes and jobs as the Party Finder knows them.
/// </summary>
/// <remarks>
/// The slot mask gives every combat ClassJob row a bit in ascending row order, starting at bit 1: the seven base
/// classes (rows 1-7) get bits 1-7, the crafters and gatherers (rows 8-18) are skipped, and rows 19-43 get bits 8-32.
/// So for every row from 19 up, <c>bit = row - 11</c>. Bit 0 is never a job.
///
/// Sources, all agreeing:
/// <list type="bullet">
/// <item>Dalamud <c>Dalamud.Game.Gui.PartyFinder.Types.JobFlags</c> (Gladiator = 1 &lt;&lt; 1 ... Pictomancer = 1 &lt;&lt; 31,
/// Beastmaster = 1 &lt;&lt; 32) plus <c>JobFlagsExtensions.ClassJob</c> for the row ids, at the Dalamud commit this
/// plugin builds against (15.0.3.9, 30509c3b).</item>
/// <item>The PfPresets plugin's <c>JobMasks</c> ("jobs ordered by ClassJob row ID, 1-based"), which writes these masks
/// into <c>AgentLookingForGroup.StoredRecruitmentInfo</c> slot flags.</item>
/// <item>PartyFinderPresets and the "dad" plugin both treat 0xFFFFFFFE (bits 1-31) as "every job selected".</item>
/// </list>
/// Dalamud's enum describes the listing data the server sends; the agent's stored recruitment slot flags use the same
/// layout according to the two preset plugins that write them.
/// </remarks>
public static class JobCatalog
{
    public static IReadOnlyList<JobInfo> All { get; } =
    [
        new("GLA", 1, 1, JobRole.Tank, false),
        new("PGL", 2, 2, JobRole.Melee, false),
        new("MRD", 3, 3, JobRole.Tank, false),
        new("LNC", 4, 4, JobRole.Melee, false),
        new("ARC", 5, 5, JobRole.PhysicalRanged, false),
        new("CNJ", 6, 6, JobRole.Healer, false),
        new("THM", 7, 7, JobRole.Caster, false),
        new("PLD", 19, 8, JobRole.Tank, true),
        new("MNK", 20, 9, JobRole.Melee, true),
        new("WAR", 21, 10, JobRole.Tank, true),
        new("DRG", 22, 11, JobRole.Melee, true),
        new("BRD", 23, 12, JobRole.PhysicalRanged, true),
        new("WHM", 24, 13, JobRole.Healer, true),
        new("BLM", 25, 14, JobRole.Caster, true),
        new("ACN", 26, 15, JobRole.Caster, false),
        new("SMN", 27, 16, JobRole.Caster, true),
        new("SCH", 28, 17, JobRole.Healer, true),
        new("ROG", 29, 18, JobRole.Melee, false),
        new("NIN", 30, 19, JobRole.Melee, true),
        new("MCH", 31, 20, JobRole.PhysicalRanged, true),
        new("DRK", 32, 21, JobRole.Tank, true),
        new("AST", 33, 22, JobRole.Healer, true),
        new("SAM", 34, 23, JobRole.Melee, true),
        new("RDM", 35, 24, JobRole.Caster, true),
        new("BLU", 36, 25, JobRole.Caster, false),
        new("GNB", 37, 26, JobRole.Tank, true),
        new("DNC", 38, 27, JobRole.PhysicalRanged, true),
        new("RPR", 39, 28, JobRole.Melee, true),
        new("SGE", 40, 29, JobRole.Healer, true),
        new("VPR", 41, 30, JobRole.Melee, true),
        new("PCT", 42, 31, JobRole.Caster, true),
        // Beastmaster: in Dalamud's JobFlags at bit 32; not a pfsear.ch job, and whether the Recruitment Criteria UI
        // offers it is unverified, so PartyFinderSlotMask never treats bit 32 as UI-producible.
        new("BST", 43, 32, JobRole.Melee, false),
    ];

    /// <summary>The job codes pfsear.ch slots can accept, in pfsear.ch' own order.</summary>
    public static IReadOnlyList<string> PfSearchJobCodes { get; } =
    [
        "PLD", "WAR", "DRK", "GNB",
        "WHM", "SCH", "AST", "SGE",
        "MNK", "DRG", "NIN", "SAM", "RPR", "VPR",
        "BRD", "MCH", "DNC",
        "BLM", "SMN", "RDM", "PCT",
    ];

    private static readonly Dictionary<string, JobInfo> ByCode =
        All.ToDictionary(j => j.Code, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<uint, JobInfo> ByClassJobId = All.ToDictionary(j => j.ClassJobId);

    private static readonly Dictionary<int, JobInfo> ByBit = All.ToDictionary(j => j.SlotBit);

    public static bool TryGetByCode(string? code, out JobInfo job)
    {
        if (code != null && ByCode.TryGetValue(code.Trim(), out var found))
        {
            job = found;
            return true;
        }

        job = null!;
        return false;
    }

    public static bool TryGetByClassJobId(uint classJobId, out JobInfo job)
    {
        if (ByClassJobId.TryGetValue(classJobId, out var found))
        {
            job = found;
            return true;
        }

        job = null!;
        return false;
    }

    public static bool TryGetBySlotBit(int bit, out JobInfo job)
    {
        if (ByBit.TryGetValue(bit, out var found))
        {
            job = found;
            return true;
        }

        job = null!;
        return false;
    }

    /// <summary>The job code for a ClassJob row id, or null for crafters, gatherers and unknown rows.</summary>
    public static string? CodeForClassJobId(uint classJobId)
        => TryGetByClassJobId(classJobId, out var job) ? job.Code : null;
}
