using System;
using System.Collections.Generic;
using System.Linq;

namespace PfSearch.Core.Jobs;

/// <summary>
/// The accepted-jobs mask of one Party Finder slot (<c>AgentLookingForGroup.RecruitmentSub.SlotFlags[i]</c>).
/// See <see cref="JobCatalog"/> for the bit layout and its sources.
/// </summary>
public static class PartyFinderSlotMask
{
    /// <summary>
    /// An omitted slot. PfPresets ("a mask of zero - which is what an omitted seat is") and PartyFinderPresets (which
    /// moves zero masks to the end of the party "like how the game handles it by default") both encode omission this
    /// way. Unverified in-game by this plugin's author; see docs/in-game-checklist.md.
    /// </summary>
    public const ulong Omitted = 0;

    /// <summary>
    /// Every bit the Recruitment Criteria job picker is known to set: bits 1-31, i.e. all base classes and jobs up to
    /// Pictomancer. 0xFFFFFFFE is what PartyFinderPresets and the "dad" plugin read back for "all jobs selected".
    /// </summary>
    public const ulong UiSelectableBits = 0xFFFF_FFFEUL;

    private static readonly ulong PfSearchJobs = JobCatalog.All.Where(j => j.IsPfSearchJob).Aggregate(0UL, (mask, job) => mask | (1UL << job.SlotBit));

    /// <summary>
    /// The mask without the base classes and limited jobs that picking a whole role in the game adds. A seat that takes
    /// nothing else keeps them: it's still open.
    /// </summary>
    public static ulong WithoutBaseClasses(ulong mask) => (mask & PfSearchJobs) is var jobs and not Omitted ? jobs : mask;

    public static ulong ForJob(string code)
    {
        if (!JobCatalog.TryGetByCode(code, out var job))
        {
            throw new ArgumentException($"Unknown job code '{code}'.", nameof(code));
        }

        return 1UL << job.SlotBit;
    }

    /// <summary>The mask accepting exactly these jobs. Throws on an unknown code.</summary>
    public static ulong ForJobs(IEnumerable<string> codes)
    {
        var mask = 0UL;
        foreach (var code in codes)
        {
            mask |= ForJob(code);
        }

        return mask;
    }

    /// <summary>Like <see cref="ForJobs"/>, but skips unknown codes and reports them instead of throwing.</summary>
    public static ulong ForJobs(IEnumerable<string> codes, out IReadOnlyList<string> unknownCodes)
    {
        var mask = 0UL;
        var unknown = new List<string>();
        foreach (var code in codes)
        {
            if (JobCatalog.TryGetByCode(code, out var job))
            {
                mask |= 1UL << job.SlotBit;
            }
            else
            {
                unknown.Add(code);
            }
        }

        unknownCodes = unknown;
        return mask;
    }

    /// <summary>The job codes in a mask, in bit order. Bits that are no known job come back as <c>bit N</c>.</summary>
    public static IReadOnlyList<string> Decode(ulong mask)
    {
        var codes = new List<string>();
        for (var bit = 0; bit < 64; bit++)
        {
            if ((mask & (1UL << bit)) == 0)
            {
                continue;
            }

            codes.Add(JobCatalog.TryGetBySlotBit(bit, out var job) ? job.Code : $"bit {bit}");
        }

        return codes;
    }

    /// <summary>
    /// Whether the in-game Recruitment Criteria window could have produced this mask: either omitted, or a non-empty
    /// selection of known class/job bits. The plugin refuses to write anything else.
    /// </summary>
    public static bool IsUiProducible(ulong mask) => mask == Omitted || (mask & ~UiSelectableBits) == 0;

    public static bool Accepts(ulong mask, string jobCode)
        => JobCatalog.TryGetByCode(jobCode, out var job) && (mask & (1UL << job.SlotBit)) != 0;

    public static string Describe(ulong mask)
        => mask == Omitted ? "omitted" : string.Join("/", Decode(mask));

    public static string ToHex(ulong mask) => $"0x{mask:X16}";

    /// <summary>Codes as the UI shows them, in pfsear.ch order where possible.</summary>
    public static string DescribeCodes(IEnumerable<string> codes)
    {
        var list = codes.ToList();
        return list.Count == 0 ? "(none)" : string.Join("/", list);
    }
}
