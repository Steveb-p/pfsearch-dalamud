using System;
using System.Collections.Generic;
using System.Linq;

namespace Tenebris.Core.Reconciliation;

/// <summary>
/// The plugin's model of the live Party Finder listing: the desired state as of the last successful Apply (or
/// "mark as applied"), updated in place when the party changes in ways that don't need the listing touched.
/// </summary>
/// <remarks>
/// A plain mutable class with a parameterless constructor because it's persisted inside the Dalamud plugin
/// configuration, which goes through Newtonsoft.Json.
/// </remarks>
public sealed class AppliedListingState
{
    public int RecruitmentId { get; set; }

    public int RecruitmentRevision { get; set; }

    public DateTimeOffset AppliedAt { get; set; }

    public List<AppliedSlot> Slots { get; set; } = [];

    public static AppliedListingState FromDesired(int recruitmentId, int recruitmentRevision, IEnumerable<DesiredSlot> desired, DateTimeOffset appliedAt)
        => new()
        {
            RecruitmentId = recruitmentId,
            RecruitmentRevision = recruitmentRevision,
            AppliedAt = appliedAt,
            Slots = desired.Select(AppliedSlot.FromDesired).ToList(),
        };

    public AppliedSlot? SlotAt(int position) => this.Slots.FirstOrDefault(s => s.Position == position);

    /// <summary>
    /// Whether this state no longer describes anything: tenebris says no recruitment is open (closed, expired), or a
    /// different one is open now. Unknown (no answer yet, or an error) is not stale.
    /// </summary>
    /// <param name="noneOpen">tenebris answered 204.</param>
    /// <param name="openRecruitmentId">The open recruitment's id, or null when unknown or none.</param>
    public bool IsStale(bool noneOpen, int? openRecruitmentId)
        => noneOpen || (openRecruitmentId is { } id && id != this.RecruitmentId);
}

public sealed class AppliedSlot
{
    public int Position { get; set; }

    public SlotKind Kind { get; set; }

    public ulong Mask { get; set; }

    public List<string> AcceptedJobs { get; set; } = [];

    public string? MemberName { get; set; }

    public string? MemberWorld { get; set; }

    public string? MemberJob { get; set; }

    public bool IsRosterMember { get; set; }

    // A method rather than a property so Newtonsoft doesn't write it into the plugin config.
    public string? GetMemberNameWithWorld() => this.MemberName == null ? null : $"{this.MemberName}@{this.MemberWorld}";

    public static AppliedSlot FromDesired(DesiredSlot slot) => new()
    {
        Position = slot.Position,
        Kind = slot.Kind,
        Mask = slot.Mask,
        AcceptedJobs = slot.AcceptedJobs.ToList(),
        MemberName = slot.MemberName,
        MemberWorld = slot.MemberWorld,
        MemberJob = slot.MemberJob,
        IsRosterMember = slot.IsRosterMember,
    };

    public bool IsSameMember(DesiredSlot slot)
        => this.MemberName != null && slot.MemberName != null
           && string.Equals(this.MemberName, slot.MemberName, StringComparison.OrdinalIgnoreCase)
           && string.Equals(this.MemberWorld, slot.MemberWorld, StringComparison.OrdinalIgnoreCase);
}
