using System;
using System.Collections.Generic;
using System.Linq;
using Tenebris.Core.Jobs;
using Tenebris.Core.Model;

namespace Tenebris.Core.Parties;

/// <summary>
/// Someone in a saved party as the Saved parties window adds or changes them: one of the token owner's characters (or
/// the character they are already) or a name and world, the jobs they play in the order they'd rather play them, and
/// where they'd rather stand. Checked as tenebris checks it, so the window can say what's wrong before sending.
/// </summary>
public sealed class PartyMemberDraft
{
    private readonly List<string> jobs = [];

    /// <summary>The member being changed, or null for someone new.</summary>
    public int? MemberId { get; private init; }

    /// <summary>The id of the character they are, or null for someone by name and world.</summary>
    public int? Character { get; set; }

    public string Name { get; set; } = "";

    public string World { get; set; } = "";

    /// <summary>In the order they'd rather play them: the first one first.</summary>
    public IReadOnlyList<string> Jobs => this.jobs;

    /// <summary>MT … R2, or null for anywhere.</summary>
    public string? Position { get; set; }

    public static PartyMemberDraft New() => new();

    public static PartyMemberDraft Of(SavedPartyMember member)
    {
        var draft = new PartyMemberDraft
        {
            MemberId = member.Id,
            Character = member.Character,
            Name = member.Character == null ? member.Name ?? "" : "",
            World = member.Character == null ? member.World ?? "" : "",
            Position = member.Position,
        };
        draft.jobs.AddRange(member.Jobs.Where(IsJob));

        return draft;
    }

    public bool Plays(string job) => this.jobs.Contains(job, StringComparer.OrdinalIgnoreCase);

    /// <summary>Adds the job after the ones they'd rather play, or takes it away; a position none of the jobs left play goes too.</summary>
    public void Toggle(string job)
    {
        var code = job.ToUpperInvariant();
        if (!IsJob(code))
        {
            return;
        }

        if (!this.jobs.Remove(code))
        {
            this.jobs.Add(code);
        }

        if (this.Position != null && !this.Takes(this.Position))
        {
            this.Position = null;
        }
    }

    /// <summary>Moves the job at the index one up (-1) or down (+1) in the order they'd rather play them.</summary>
    public void Move(int index, int by)
    {
        var to = index + by;
        if (index < 0 || index >= this.jobs.Count || to < 0 || to >= this.jobs.Count)
        {
            return;
        }

        (this.jobs[index], this.jobs[to]) = (this.jobs[to], this.jobs[index]);
    }

    /// <summary>The positions one of their jobs plays, as tenebris allows: by role.</summary>
    public IReadOnlyList<string> PositionsTaken => Positions.All.Where(this.Takes).ToList();

    /// <summary>What keeps tenebris from taking it, or null.</summary>
    public string? Problem
    {
        get
        {
            if (this.jobs.Count == 0)
            {
                return "Tick the jobs they play.";
            }

            if (this.Character == null && this.Name.Trim().Length > NameLength)
            {
                return $"A name has {NameLength} characters at most.";
            }

            if (this.Character == null && this.World.Trim().Length > WorldLength)
            {
                return $"A world has {WorldLength} characters at most.";
            }

            return this.Position != null && !this.Takes(this.Position) ? $"{this.Position} isn't for any of these jobs." : null;
        }
    }

    public PartyMemberRequest ToRequest()
    {
        var byName = this.Character == null;
        return new PartyMemberRequest(
            this.Character,
            byName ? Trimmed(this.Name) : null,
            byName ? Trimmed(this.World) : null,
            this.jobs.ToList(),
            this.Position);
    }

    public const int NameLength = 190;
    public const int WorldLength = 50;

    private bool Takes(string position)
    {
        var role = RoleOfPosition(position);
        return this.jobs.Any(job => JobCatalog.TryGetByCode(job, out var info) && JobIconSet.RoleOf(info) == role);
    }

    private static PartyRole RoleOfPosition(string position) => position switch
    {
        Positions.MT or Positions.OT => PartyRole.Tank,
        Positions.H1 or Positions.H2 => PartyRole.Healer,
        _ => PartyRole.Dps,
    };

    private static bool IsJob(string job) => JobCatalog.TenebrisJobCodes.Contains(job, StringComparer.OrdinalIgnoreCase);

    private static string? Trimmed(string value) => value.Trim() is { Length: > 0 } trimmed ? trimmed : null;
}
