using System;
using System.Collections.Generic;
using System.Linq;
using PfSearch.Core.Drafting;
using PfSearch.Core.Model;

namespace PfSearch.Core.Reconciliation;

/// <summary>How a member's new job is recorded.</summary>
public enum JobSwapRoute
{
    /// <summary>On an accepted member's registration.</summary>
    Registration,

    /// <summary>On the slot's occupant: someone a sync recorded, or it's held for.</summary>
    Occupant,

    /// <summary>pfsear.ch doesn't have them in the party yet: kept here for the next sync (<see cref="JobPicks"/>).</summary>
    Pick,
}

/// <summary>
/// A slot's member put on another job, one they switched to in the game or any a leader picks, or given other jobs to
/// flex to. Most switches are passing, so a slot keeps its member's job until a leader says otherwise.
/// </summary>
/// <param name="Slot">"H2", or "the SCH/SGE slot".</param>
/// <param name="Job">The job they hold the slot with.</param>
/// <param name="FlexJobs">The other jobs they'd swap to, from then on.</param>
public sealed record JobSwap(JobSwapRoute Route, int Position, string Slot, string Name, string World, string Job, string NewJob, IReadOnlyList<string> FlexJobs)
{
    /// <summary>The switch to ask about: they're on another job now, one a slot can take. Null when there's none.</summary>
    public static JobSwap? Of(Slot slot, DesiredSlot desired)
        => desired.Kind == SlotKind.Seated && JobPicks.IsUsable(desired.CurrentJob) && !Same(desired.CurrentJob!, desired.MemberJob)
            ? To(slot, desired, desired.CurrentJob!)
            : null;

    /// <summary>
    /// The slot's member on <paramref name="job"/>, or null when it has none whose job can be changed. On one they flex
    /// to, they flex to their old one instead.
    /// </summary>
    public static JobSwap? To(Slot slot, DesiredSlot desired, string job)
        => Record(slot, desired, job, desired.MemberFlexJobs.Any(j => Same(j, job))
            ? desired.MemberFlexJobs.Select(j => Same(j, job) ? desired.MemberJob! : j)
            : desired.MemberFlexJobs);

    /// <summary>The slot's member on the job they have, flexing to <paramref name="job"/> too, or not any more. Null as for <see cref="To"/>.</summary>
    public static JobSwap? ToggleFlex(Slot slot, DesiredSlot desired, string job)
        => desired.MemberJob == null || Same(job, desired.MemberJob) ? null
            : Record(slot, desired, desired.MemberJob, desired.MemberFlexJobs.Any(j => Same(j, job))
                ? desired.MemberFlexJobs.Where(j => !Same(j, job))
                : desired.MemberFlexJobs.Append(job));

    private static JobSwap? Record(Slot slot, DesiredSlot desired, string job, IEnumerable<string> flexJobs)
        => RouteOf(slot, desired) is { } route
            ? new JobSwap(route, slot.Position, slot.Name, desired.MemberName!, desired.MemberWorld!, desired.MemberJob!, job, flexJobs.ToList())
            : null;

    /// <summary>
    /// How the job of the slot's member would be recorded, or null: nobody's there, or it's held for someone who isn't
    /// in the party yet, whose jobs change with who it's held for.
    /// </summary>
    public static JobSwapRoute? RouteOf(Slot slot, DesiredSlot desired)
    {
        if (desired is not { MemberName: not null, MemberWorld: not null, MemberJob: not null })
        {
            return null;
        }

        if (slot.Accepted is { IsAccepted: true })
        {
            return JobSwapRoute.Registration;
        }

        return desired.Kind != SlotKind.Seated ? null
            : slot.Occupant is { } occupant && desired.IsOccupant && IsRecorded(occupant) ? JobSwapRoute.Occupant
            : JobSwapRoute.Pick;
    }

    /// <summary>The job pfsear.ch has a party member on, or null when no sync has recorded them.</summary>
    public static string? RecordedJob(Recruitment recruitment, string name, string world)
    {
        var member = new PartyMember(name, world, null);
        return recruitment.Slots.Select(s => s.Accepted is { IsAccepted: true } a
                ? (member.IsCharacter(a.Character.Name, a.Character.World) ? a.Job : null)
                : s.Occupant is { IsNamed: true } o && IsRecorded(o) && member.IsCharacter(o.Name!, o.World!) ? o.Job : null)
            .FirstOrDefault(j => j != null);
    }

    /// <summary>A sync saw them on that job; for a slot held for someone not seen in the party yet, the job is the leader's guess.</summary>
    public static bool IsRecorded(Occupant occupant) => occupant is not { Held: true, InParty: false };

    private static bool Same(string a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
