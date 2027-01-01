using System;
using System.Collections.Generic;
using System.Linq;
using PfSearch.Core.Jobs;
using PfSearch.Core.Model;

namespace PfSearch.Core.Drafting;

/// <param name="SeatIndex">The listing seat this slot came from (0-based).</param>
/// <param name="Jobs">PfSearch job codes the slot takes, in pfsear.ch order.</param>
/// <param name="DroppedJobs">What the seat also took that a pfsear.ch slot can't (base classes, Blue Mage, ...).</param>
public sealed record DraftSlot(int SeatIndex, IReadOnlyList<string> Jobs, IReadOnlyList<string> DroppedJobs, bool IsLeader);

/// <summary>
/// A recruitment drafted from what this client has of the party's listing, before it's sent: the leader's own listing,
/// or for a member the party's Recruitment Criteria or the party leader's listing. The slots, duty and leader come
/// from the game and are fixed; the title, notes, earliest start and positions are prefilled and can be edited.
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
        string notes,
        int? partySize = null,
        string source = "",
        SeatJob? leaderSeatJob = null,
        IReadOnlyList<SeatJob>? occupantSeatJobs = null,
        DraftLeader? partyLeader = null,
        bool ledByPartyLeader = false,
        ulong? listingId = null,
        IReadOnlyList<HeldDraftSlot>? plannedSeats = null)
    {
        this.partySize = partySize;
        this.Planned = plannedSeats != null;
        this.ListingId = listingId is 0 ? null : listingId;
        this.PartyLeader = partyLeader;
        this.LedByPartyLeader = ledByPartyLeader;
        this.LeaderSeatJob = leaderSeatJob;
        this.OccupantSeatJobs = occupantSeatJobs ?? [];
        this.Slots = slots;
        this.Occupants = occupants;
        this.Leader = leader;
        this.LeaderJob = leaderJob;
        this.Duty = duty;
        this.Blockers = blockers;
        this.Warnings = warnings;
        this.Title = title;
        this.Notes = notes;
        this.Source = source;

        var taken = slots.Select(s => s.Jobs).Concat(occupants.Select(o => (IReadOnlyList<string>)[o.Job])).ToList();
        this.HeldSlots = plannedSeats ?? StandardHolds.Missing(taken, partySize);

        // Positions: guessed over the slots, the occupants, then the slots to hold, in the order they're sent (8-seat parties only).
        var guessed = Positions.Guess(taken.Concat(this.HeldSlots.Select(h => h.Jobs)).ToList(), partySize);
        this.labels = guessed.ToArray();
        this.Placement = SavedPartyPlacement.None(this.HeldSlots.Count);
    }

    private readonly string?[] labels;
    private readonly int? partySize;

    /// <summary>
    /// The seats of the standard setup the listing leaves out, which can be held on pfsear.ch for the rest of the party
    /// (by job alone, for whoever plays them): empty unless it's an 8-seat party some of them are missing from. For a
    /// planned one, every seat but the leader's: open to anyone until it's held for someone.
    /// </summary>
    public IReadOnlyList<HeldDraftSlot> HeldSlots { get; }

    /// <summary>Who sees it on pfsear.ch.</summary>
    public Audience Audience { get; set; } = Audience.Everyone;

    /// <summary>The leader's answer to holding <see cref="HeldSlots"/>: null until they give one.</summary>
    public bool? HoldRest { get; set; }

    /// <summary>Whether <see cref="HeldSlots"/> are sent: always for a planned one, whose seats they are.</summary>
    public bool Holds => (this.Planned || this.HoldRest == true) && this.HeldSlots.Count > 0;

    /// <summary>For a planned one: asks those its seats are held for whether they can make it, before anyone else sees it.</summary>
    public bool AskFirst { get; set; }

    /// <summary>Whether a planned one has anyone to ask: a seat held for someone.</summary>
    public bool HasAnyoneToAsk => this.Planned && this.HeldSlots.Where((_, i) => this.HolderOf(i) != null).Any();

    private bool Asks => this.Planned && this.AskFirst;

    /// <summary>
    /// The same recruitment for a later time: only the leader is in it, and none of its seats depend on who's in the party
    /// now or what the listing recruits for. An 8-seat one has the standard setup, others the seats of the listing.
    /// </summary>
    public RecruitmentDraft ForLater()
    {
        var leaderSlot = this.Slots[this.LeaderPosition];
        IReadOnlyList<HeldDraftSlot> seats = StandardHolds.Missing([leaderSlot.Jobs], this.partySize);
        if (seats.Count == 0)
        {
            seats = this.Slots.Where(s => !s.IsLeader && s.Jobs.Count > 0).Select(s => s.Jobs)
                .Concat(this.Occupants.Select(o => RoleOf(o.Job)))
                .Select((jobs, i) => new HeldDraftSlot($"seat {i + 1}", jobs)).ToList();
        }

        return new RecruitmentDraft([leaderSlot], [], this.Leader, this.LeaderJob, this.Duty, this.LeaderJob == null ? this.Blockers : [], [],
            this.Title, this.Notes, this.partySize, this.Source, this.LeaderSeatJob, plannedSeats: seats);
    }

    private static IReadOnlyList<string> RoleOf(string job)
        => Positions.All.Select(Positions.JobsOf).FirstOrDefault(jobs => jobs.Contains(job, StringComparer.OrdinalIgnoreCase)) ?? [job];

    /// <summary>The saved party the held seats are held for members of, or null to hold them for whoever plays their jobs.</summary>
    public SavedParty? SavedParty { get; private set; }

    /// <summary>The saved party's members already in the game's party: theirs are seats of the listing, not ones to hold.</summary>
    public IReadOnlyList<SavedPartyMember> SavedPartyInParty { get; private set; } = [];

    /// <summary>The saved party's other members: the ones a seat can be held for, whether they're coming or not.</summary>
    public IReadOnlyList<SavedPartyMember> SavedPartyToHold { get; private set; } = [];

    /// <summary>Ids of the members of <see cref="SavedPartyToHold"/> coming.</summary>
    public IReadOnlySet<int> Coming { get; private set; } = new HashSet<int>();

    /// <summary>Ids of those not coming whose seat is kept for a guest; the others' is open to anyone.</summary>
    public IReadOnlySet<int> Guests { get; private set; } = new HashSet<int>();

    /// <summary>Whose seat each held one is, and what it's for.</summary>
    public SavedPartyPlacement Placement { get; private set; } = SavedPartyPlacement.None(0);

    // Who seats are held for by hand, by the standard position each stands for.
    private readonly Dictionary<string, Occupant> picks = [];

    private List<CharacterName> InParty()
    {
        var inParty = new List<CharacterName> { new(this.Leader.Name, this.Leader.World) };
        if (this.PartyLeader != null)
        {
            inParty.Add(new CharacterName(this.PartyLeader.Name, this.PartyLeader.World));
        }

        inParty.AddRange(this.Occupants.Where(o => o.Name != null && o.World != null).Select(o => new CharacterName(o.Name!, o.World!)));
        return inParty;
    }

    /// <summary>
    /// Holds the seats for members of <paramref name="party"/> (null: for whoever plays their jobs, whoever was picked by hand): those in
    /// <paramref name="coming"/>, or everyone not in the game's party already when it's null. The seat of someone not
    /// coming is open to anyone, or held for a guest when they're in <paramref name="guests"/>.
    /// </summary>
    public void HoldFor(SavedParty? party, IEnumerable<int>? coming = null, IEnumerable<int>? guests = null)
    {
        this.SavedParty = party;
        if (party == null)
        {
            this.picks.Clear();
            this.SavedPartyInParty = [];
            this.SavedPartyToHold = [];
            this.Coming = new HashSet<int>();
            this.Guests = new HashSet<int>();
            this.Placement = SavedPartyPlacement.None(this.HeldSlots.Count);
            return;
        }

        this.SavedPartyToHold = SavedPartyHolds.NotInParty(party, this.InParty());
        this.SavedPartyInParty = party.Members.Except(this.SavedPartyToHold).ToList();
        this.Coming = (coming ?? this.SavedPartyToHold.Select(m => m.Id)).Where(id => this.SavedPartyToHold.Any(m => m.Id == id)).ToHashSet();
        this.Guests = (guests ?? []).Where(id => !this.Coming.Contains(id) && this.SavedPartyToHold.Any(m => m.Id == id)).ToHashSet();
        foreach (var (standard, holder) in this.picks.ToList())
        {
            if (this.SavedPartyToHold.Any(m => !this.Coming.Contains(m.Id) && IsSame(holder, m.Name, m.World)))
            {
                this.picks.Remove(standard);
            }
        }

        this.PlaceSavedParty();
    }

    /// <summary>Gives the saved party's members the seats nobody was picked for by hand, leaving out who was.</summary>
    private void PlaceSavedParty()
    {
        var left = this.SavedPartyToHold.Where(m => !this.picks.Values.Any(p => IsSame(p, m.Name, m.World))).ToList();
        var away = left.Where(m => !this.Coming.Contains(m.Id)).ToList();
        var placed = SavedPartyHolds.Place(
            this.HeldSlots.Where(h => !this.picks.ContainsKey(h.Standard)).ToList(),
            left.Where(m => this.Coming.Contains(m.Id)).ToList(),
            away.Where(m => this.Guests.Contains(m.Id)).ToList(),
            away.Where(m => !this.Guests.Contains(m.Id)).ToList());
        var holds = new Queue<SavedPartyHold?>(placed.Holds);
        this.Placement = placed with { Holds = this.HeldSlots.Select(h => this.picks.ContainsKey(h.Standard) ? null : holds.Dequeue()).ToList() };
    }

    /// <summary>
    /// Holds seat <paramref name="index"/> for someone picked by hand: by name, or for whoever plays the jobs when it's
    /// null. Someone picked who had another seat moves; the saved party's other members share the seats left.
    /// </summary>
    /// <param name="jobs">The ones of the seat's jobs they'd play: at least one.</param>
    public void PickHolder(int index, string? name, string? world, IReadOnlyList<string> jobs)
    {
        name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        world = name == null || string.IsNullOrWhiteSpace(world) ? null : world.Trim();
        foreach (var standard in this.picks.Where(p => IsSame(p.Value, name, world)).Select(p => p.Key).ToList())
        {
            this.picks.Remove(standard);
        }

        var holder = HolderOn(name, world, jobs);
        this.picks[this.HeldSlots[index].Standard] = holder;
        var members = this.SavedPartyToHold.Where(m => IsSame(holder, m.Name, m.World)).Select(m => m.Id).ToList();
        this.Coming = this.Coming.Union(members).ToHashSet();
        this.Guests = this.Guests.Except(members).ToHashSet();
        this.PlaceSavedParty();
    }

    /// <summary>Opens seat <paramref name="index"/> of a planned one to anyone again. A saved party's member it was held for isn't coming then.</summary>
    public void OpenSeat(int index)
    {
        var holder = this.HolderOf(index);
        this.picks.Remove(this.HeldSlots[index].Standard);
        var members = this.SavedPartyToHold.Where(m => this.SeatOf(index)?.Member.Id == m.Id || (holder != null && IsSame(holder, m.Name, m.World))).Select(m => m.Id).ToList();
        this.Coming = this.Coming.Except(members).ToHashSet();
        this.Guests = this.Guests.Except(members).ToHashSet();
        this.PlaceSavedParty();
    }

    /// <summary>Takes over who an earlier draft of the same listing has seats held for, but for who's in the party by now.</summary>
    public void KeepHolders(RecruitmentDraft earlier)
    {
        this.picks.Clear();
        this.HoldRest = earlier.HoldRest;
        var away = earlier.SavedPartyToHold.Select(m => m.Id).Except(earlier.Coming).ToHashSet();
        this.HoldFor(earlier.SavedParty, earlier.SavedParty?.Members.Select(m => m.Id).Where(id => !away.Contains(id)), earlier.Guests);
        foreach (var (standard, holder) in earlier.picks)
        {
            if (this.HeldSlots.Any(h => h.Standard == standard) && !this.InParty().Any(c => IsSame(holder, c.Name, c.World)))
            {
                this.picks[standard] = holder;
            }
        }

        this.PlaceSavedParty();
    }

    /// <summary>Who held seat <paramref name="index"/> is held for, by name or by their jobs alone, or null when it's open to anyone.</summary>
    public Occupant? HolderOf(int index)
        => this.picks.TryGetValue(this.HeldSlots[index].Standard, out var picked) ? picked
            : this.HeldFor(index) is { } hold ? HolderOn(hold.Member.Name, hold.Member.World, hold.Jobs)
            : this.SeatOf(index) is { Use: SeatUse.Open } || (this.Planned && this.SeatOf(index) == null) ? null
            : HolderOn(null, null, this.HeldSlots[index].Jobs);

    /// <summary>Where a friend is already, other than in held seat <paramref name="index"/>: in the party, or held a seat they'd leave for this one.</summary>
    public FriendSpot? SpotOf(HoldFriend friend, int index)
    {
        if (friend.Is(this.Leader.Name, this.Leader.World))
        {
            return new FriendSpot(this.SlotLabel(0) ?? "a slot", this.SlotLabel(0));
        }

        for (var i = 0; i < this.Occupants.Count; i++)
        {
            if (friend.Is(this.Occupants[i].Name, this.Occupants[i].World))
            {
                return new FriendSpot(this.OccupantLabel(i) ?? "a slot", this.OccupantLabel(i));
            }
        }

        for (var i = 0; i < this.HeldSlots.Count; i++)
        {
            if (i != index && this.HolderOf(i) is { Name: not null } holder && friend.Is(holder.Name, holder.World))
            {
                return new FriendSpot(this.HeldLabel(i) ?? $"the {SlotNames.Of(this.HeldSlots[i].Jobs)} slot", this.HeldLabel(i), Movable: true);
            }
        }

        return null;
    }

    private static Occupant HolderOn(string? name, string? world, IReadOnlyList<string> jobs)
        => new(name, world, jobs[0], Held: true, FlexJobs: jobs.Skip(1).ToList());

    /// <summary>Whether that's the holder's name and world, in any case. A world missing on either side fits any.</summary>
    private static bool IsSame(Occupant holder, string? name, string? world)
        => holder.Name != null && new HoldFriend(holder.Name, holder.World, []).Is(name, world);

    /// <summary>Who held seat <paramref name="index"/> is held for, or null for whoever plays its jobs.</summary>
    public SavedPartyHold? HeldFor(int index) => this.SeatOf(index) is { Use: SeatUse.Coming } hold ? hold : null;

    /// <summary>Whose seat held seat <paramref name="index"/> is, coming or not, or null when it's nobody's.</summary>
    public SavedPartyHold? SeatOf(int index) => index < this.Placement.Holds.Count ? this.Placement.Holds[index] : null;

    /// <summary>The job your slot takes and where it came from (your seat in the listing, or your current job).</summary>
    public SeatJob? LeaderSeatJob { get; }

    /// <summary>Party members on no job a slot takes, who need one picked before it can be opened.</summary>
    public IReadOnlyList<SeatedMember> NeedJob { get; private set; } = [];

    /// <summary>Works out <see cref="NeedJob"/> from the party the draft was made of.</summary>
    public RecruitmentDraft WithParty(IReadOnlyList<SeatedMember> party)
    {
        this.NeedJob = party.Where(m => m.ChosenJob == null && !JobPicks.IsUsable(m.JobCode)
                                        && !(m.Name == this.Leader.Name && m.World == this.Leader.World)
                                        && !this.Occupants.Any(o => o.Name == m.Name && o.World == m.World)).ToList();
        return this;
    }

    /// <summary>For each occupant, the job and where it came from.</summary>
    public IReadOnlyList<SeatJob> OccupantSeatJobs { get; }

    /// <summary>Where the draft was read from, for the preview.</summary>
    public string Source { get; }

    /// <summary>The position of slot <paramref name="index"/> (in <see cref="Slots"/>), or null.</summary>
    public string? SlotLabel(int index) => this.labels[index];

    /// <summary>The position of occupant <paramref name="index"/> (in <see cref="Occupants"/>), or null.</summary>
    public string? OccupantLabel(int index) => this.labels[this.Slots.Count + index];

    /// <summary>Sets a slot's position; refuses one another slot or occupant already has.</summary>
    public bool TrySetSlotLabel(int index, string? label) => this.TrySetLabel(index, label);

    /// <summary>Sets an occupant's position; refuses one another slot or occupant already has.</summary>
    public bool TrySetOccupantLabel(int index, string? label) => this.TrySetLabel(this.Slots.Count + index, label);

    /// <summary>The position of held slot <paramref name="index"/> (in <see cref="HeldSlots"/>), or null.</summary>
    public string? HeldLabel(int index) => this.labels[this.HeldLabelIndex(index)];

    /// <summary>Sets a held slot's position; refuses one another slot or occupant already has.</summary>
    public bool TrySetHeldLabel(int index, string? label) => this.TrySetLabel(this.HeldLabelIndex(index), label);

    /// <summary>Where held slot <paramref name="index"/> is among the positions: after the slots and the occupants.</summary>
    public int HeldLabelIndex(int index) => this.Slots.Count + this.Occupants.Count + index;

    /// <summary>Whether a position is free for the slot or occupant at <paramref name="labelIndex"/> (null always is).</summary>
    public bool IsLabelFree(string? label, int labelIndex)
        => label == null || !this.labels.Where((l, i) => i != labelIndex && this.IsSent(i) && l == label).Any();

    /// <summary>Whether the slot at <paramref name="labelIndex"/> is sent: a held one of a listing only once the leader says to hold them.</summary>
    private bool IsSent(int labelIndex) => labelIndex < this.HeldLabelIndex(0) || this.Holds;

    /// <summary>Takes over what the leader filled in on an earlier draft. A title that's only the earlier duty's name follows the duty.</summary>
    public void KeepDetails(RecruitmentDraft earlier)
    {
        var title = earlier.Title.Trim();
        if (title.Length > 0 && (title != RecruitmentDraftBuilder.PrefillTitle(earlier.Duty, "") || earlier.Duty == this.Duty))
        {
            this.Title = earlier.Title;
        }

        this.Notes = earlier.Notes;
        this.EarliestStart = earlier.EarliestStart;
        this.Duration = earlier.Duration;
        this.Audience = earlier.Audience;
        this.AskFirst = earlier.AskFirst;
        this.KeepHolders(earlier);
        this.KeepPositions(earlier);
    }

    /// <summary>Takes over the positions of an earlier draft of the same listing, for every slot that's the same in both.</summary>
    public void KeepPositions(RecruitmentDraft earlier)
    {
        var same = new List<(int Index, string? Label)>();
        for (var i = 0; i < Math.Min(this.Slots.Count, earlier.Slots.Count); i++)
        {
            if (this.Slots[i].Jobs.SequenceEqual(earlier.Slots[i].Jobs) && (i > 0 || this.Leader.NameWithWorld == earlier.Leader.NameWithWorld))
            {
                same.Add((i, earlier.SlotLabel(i)));
            }
        }

        for (var i = 0; i < this.Occupants.Count; i++)
        {
            var before = earlier.Occupants.ToList().IndexOf(this.Occupants[i]);
            if (before >= 0)
            {
                same.Add((this.Slots.Count + i, earlier.OccupantLabel(before)));
            }
        }

        if (this.HeldSlots.Count == earlier.HeldSlots.Count)
        {
            same.AddRange(this.HeldSlots.Select((h, i) => (h, i)).Where(x => x.h.Jobs.SequenceEqual(earlier.HeldSlots[x.i].Jobs))
                .Select(x => (this.HeldLabelIndex(x.i), earlier.HeldLabel(x.i))));
        }

        foreach (var (index, label) in same)
        {
            for (var i = 0; label != null && i < this.labels.Length; i++)
            {
                this.labels[i] = this.labels[i] == label ? null : this.labels[i];
            }

            this.labels[index] = label;
        }
    }

    private bool TrySetLabel(int labelIndex, string? label)
    {
        if (label != null && !Positions.IsPosition(label))
        {
            return false;
        }

        if (!this.IsLabelFree(label, labelIndex))
        {
            return false;
        }

        this.labels[labelIndex] = label;
        return true;
    }

    /// <summary>The leader's slot first, then the listing's open seats in order.</summary>
    public IReadOnlyList<DraftSlot> Slots { get; }

    /// <summary>The other members already in the party, in seat order: each gets a slot of its own on pfsear.ch, with them in it.</summary>
    public IReadOnlyList<Occupant> Occupants { get; }

    public DraftLeader Leader { get; }

    /// <summary>For a member's draft: the party's leader in the game, who can lead it on pfsear.ch instead of the local player.</summary>
    public DraftLeader? PartyLeader { get; }

    /// <summary>
    /// <see cref="Leader"/> is the party's leader, not the local player: pfsear.ch has whoever claimed that character lead
    /// it, and the token owner co-lead it.
    /// </summary>
    public bool LedByPartyLeader { get; }

    /// <summary>Whose listing it's read from: the party's leader in the game, or the local player for their own.</summary>
    public DraftLeader ListingOwner => this.PartyLeader ?? this.Leader;

    /// <summary>The game's id of the listing it's read from, when known.</summary>
    public ulong? ListingId { get; }

    /// <summary>The leader's current job, when it's one a pfsear.ch slot can take.</summary>
    public string? LeaderJob { get; }

    public ResolvedDuty Duty { get; }

    /// <summary>Problems with what the game says (a seat with no pfsear.ch job, the leader's job). Editing can't fix these.</summary>
    public IReadOnlyList<string> Blockers { get; }

    public IReadOnlyList<string> Warnings { get; }

    public string Title { get; set; }

    public string Notes { get; set; }

    /// <summary>The party won't start before this. Must be in the future when sent.</summary>
    public DateTimeOffset? EarliestStart { get; set; }

    /// <summary>For a party that isn't up in the game yet, which starts at <see cref="EarliestStart"/>.</summary>
    public bool Planned { get; }

    /// <summary>How long the party plans to play, in minutes, or null when the leader doesn't say.</summary>
    public int? Duration { get; set; }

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

        if (!this.LedByPartyLeader && claimedCharacters == null)
        {
            problems.Add("Your pfsear.ch characters aren't loaded yet.");
        }
        else if (!this.LedByPartyLeader && this.FindLeaderCharacter(claimedCharacters!) == null)
        {
            problems.Add($"{this.Leader.NameWithWorld} isn't one of your characters on pfsear.ch. Claim it there first.");
        }

        var title = this.Title.Trim();
        if (title.Length == 0)
        {
            problems.Add(this.Planned && this.Duty.ContentFinderConditionId == null ? "Pick a duty, or give it a title." : "Give it a title.");
        }
        else if (title.Length > TitleMaxLength)
        {
            problems.Add($"The title is {title.Length} characters long; {TitleMaxLength} at most.");
        }

        if (this.Notes.Length > NotesMaxLength)
        {
            problems.Add($"The notes are {this.Notes.Length} characters long; {NotesMaxLength} at most.");
        }

        if (this.Asks && !this.HasAnyoneToAsk)
        {
            problems.Add("There's nobody to ask first: hold a seat for someone, or untick \"Ask the party first\".");
        }

        if (!this.Planned && this.HeldSlots.Count > 0 && this.HoldRest == null)
        {
            problems.Add($"Say whether to hold the seats your listing leaves out ({StandardHolds.Describe(this.HeldSlots)}) for the rest of your party.");
        }

        var given = this.labels.Where((l, i) => l != null && this.IsSent(i)).ToList();
        if (given.Count != given.Distinct().Count())
        {
            problems.Add("Each position can be given to one slot only.");
        }

        if (this.EarliestStart is { } earliest && earliest <= now)
        {
            problems.Add("The start has to be in the future.");
        }

        if (this.Planned && this.EarliestStart == null)
        {
            problems.Add("Say when it starts.");
        }

        return problems;
    }

    /// <summary>The request body. Throws when <see cref="Problems"/> isn't empty.</summary>
    public CreateRecruitmentRequest ToRequest(DateTimeOffset now, IReadOnlyList<Character>? claimedCharacters)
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
            Live = !this.Planned,
            Duration = this.Duration,
            Audience = this.Audience.Private && !this.Asks ? this.Audience.ToRequest() : null,
            AskFirst = this.Asks,
            LeaderCharacterId = this.LedByPartyLeader ? null : this.FindLeaderCharacter(claimedCharacters!)!.Id,
            LeaderCharacter = this.LedByPartyLeader ? new CharacterName(this.Leader.Name, this.Leader.World) : null,
            Slots = this.SlotRequests(this.Holds),
            LeaderPosition = this.LeaderPosition,
            LeaderJob = this.LeaderJob!,
            Occupants = this.Occupants.Select((o, i) => OccupantRequest.Of(o, this.OccupantLabel(i))).ToList(),
            ListingOwner = new CharacterName(this.ListingOwner.Name, this.ListingOwner.World),
            ListingId = this.Planned ? null : ListingIds.Format(this.ListingId),
        };
    }

    /// <summary>The slots, then the held ones when <paramref name="hold"/>.</summary>
    private List<SlotRequest> SlotRequests(bool hold)
        => this.Slots.Select((s, i) => new SlotRequest(s.Jobs.ToList(), this.SlotLabel(i)))
            .Concat(hold ? this.HeldSlots.Select((h, i) => this.HeldRequest(h, i)) : [])
            .ToList();

    private SlotRequest HeldRequest(HeldDraftSlot slot, int index)
        => this.HolderOf(index) is { } holder
            ? new SlotRequest(slot.Jobs.ToList(), this.HeldLabel(index), true, holder.Name, holder.World, holder.Jobs.Count < slot.Jobs.Count ? holder.Jobs : null)
            : new SlotRequest(slot.Jobs.ToList(), this.HeldLabel(index));
}
