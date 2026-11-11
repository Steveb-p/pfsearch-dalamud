using System;
using System.Collections.Generic;
using System.Linq;
using Tenebris.Core.Model;

namespace Tenebris.Core.Drafting;

/// <param name="SeatIndex">The listing seat this slot came from (0-based).</param>
/// <param name="Jobs">Tenebris job codes the slot takes, in tenebris order.</param>
/// <param name="DroppedJobs">What the seat also took that a tenebris slot can't (base classes, Blue Mage, ...).</param>
public sealed record DraftSlot(int SeatIndex, IReadOnlyList<string> Jobs, IReadOnlyList<string> DroppedJobs, bool IsLeader);

/// <summary>
/// A recruitment drafted from the leader's live listing, before it's sent. The slots, duty and leader come from the
/// game and are fixed; the title, notes and earliest start are prefilled and the leader can edit them.
/// </summary>
public sealed class RecruitmentDraft
{
    public const int TitleMaxLength = 100;
    public const int NotesMaxLength = 2000;

    internal RecruitmentDraft(
        IReadOnlyList<DraftSlot> slots,
        IReadOnlyList<Occupant> occupants,
        DraftLeader leader,
        string? leaderJob,
        ResolvedDuty duty,
        IReadOnlyList<string> blockers,
        IReadOnlyList<string> warnings,
        string title,
        string notes)
    {
        this.Slots = slots;
        this.Occupants = occupants;
        this.Leader = leader;
        this.LeaderJob = leaderJob;
        this.Duty = duty;
        this.Blockers = blockers;
        this.Warnings = warnings;
        this.Title = title;
        this.Notes = notes;
    }

    /// <summary>The leader's slot first, then the listing's open seats in order.</summary>
    public IReadOnlyList<DraftSlot> Slots { get; }

    /// <summary>The other members already in the party, in seat order: each gets a slot of its own on tenebris, with them in it.</summary>
    public IReadOnlyList<Occupant> Occupants { get; }

    public DraftLeader Leader { get; }

    /// <summary>The leader's current job, when it's one a tenebris slot can take.</summary>
    public string? LeaderJob { get; }

    public ResolvedDuty Duty { get; }

    /// <summary>Problems with what the game says (a seat with no tenebris job, the leader's job). Editing can't fix these.</summary>
    public IReadOnlyList<string> Blockers { get; }

    public IReadOnlyList<string> Warnings { get; }

    public string Title { get; set; }

    public string Notes { get; set; }

    /// <summary>The party won't start before this. Must be in the future when sent.</summary>
    public DateTimeOffset? EarliestStart { get; set; }

    /// <summary>The leader's position in <see cref="Slots"/>: always the first.</summary>
    public int LeaderPosition => 0;

    /// <summary>The logged-in character among the token owner's claimed ones (name + home world), or null.</summary>
    public Character? FindLeaderCharacter(IReadOnlyList<Character> claimedCharacters)
        => claimedCharacters.FirstOrDefault(c =>
            string.Equals(c.Name.Trim(), this.Leader.Name.Trim(), StringComparison.OrdinalIgnoreCase)
            && string.Equals(c.World.Trim(), this.Leader.World.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Everything standing in the way of sending, as messages for the leader. Empty: it can be sent.</summary>
    /// <param name="claimedCharacters">The token owner's characters from <c>GET /api/plugin/me</c>; null while not loaded.</param>
    public IReadOnlyList<string> Problems(DateTimeOffset now, IReadOnlyList<Character>? claimedCharacters)
    {
        var problems = new List<string>(this.Blockers);

        if (claimedCharacters == null)
        {
            problems.Add("Your tenebris characters aren't loaded yet.");
        }
        else if (this.FindLeaderCharacter(claimedCharacters) == null)
        {
            problems.Add($"{this.Leader.NameWithWorld} isn't one of your characters on tenebris. Claim it there first.");
        }

        var title = this.Title.Trim();
        if (title.Length == 0)
        {
            problems.Add("Give it a title.");
        }
        else if (title.Length > TitleMaxLength)
        {
            problems.Add($"The title is {title.Length} characters long; {TitleMaxLength} at most.");
        }

        if (this.Notes.Length > NotesMaxLength)
        {
            problems.Add($"The notes are {this.Notes.Length} characters long; {NotesMaxLength} at most.");
        }

        if (this.EarliestStart is { } earliest && earliest <= now)
        {
            problems.Add("The earliest start has to be in the future.");
        }

        return problems;
    }

    /// <summary>The request body. Throws when <see cref="Problems"/> isn't empty.</summary>
    public CreateRecruitmentRequest ToRequest(DateTimeOffset now, IReadOnlyList<Character> claimedCharacters)
    {
        var problems = this.Problems(now, claimedCharacters);
        if (problems.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", problems));
        }

        var notes = this.Notes.Trim();
        return new CreateRecruitmentRequest
        {
            Title = this.Title.Trim(),
            DutyExternalId = this.Duty.ContentFinderConditionId,
            Notes = notes.Length == 0 ? null : notes,
            EarliestStart = this.EarliestStart,
            LeaderCharacterId = this.FindLeaderCharacter(claimedCharacters)!.Id,
            Slots = this.Slots.Select(s => (IReadOnlyList<string>)s.Jobs.ToList()).ToList(),
            LeaderPosition = this.LeaderPosition,
            LeaderJob = this.LeaderJob!,
            Occupants = this.Occupants.ToList(),
        };
    }
}
