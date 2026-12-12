using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Tenebris.Core.Model;

// Shapes from docs/plugin-api.md in the tenebris repository (the "recruitment" revision). Property names are camelCase on the wire;
// TenebrisJson.Options maps them. Collections default to empty so a missing array never surfaces as null.

/// <summary>
/// A tenebris user, shown only by a character, never by their Discord name: <see cref="Character"/> is the one they
/// claimed first, or null when they have none.
/// </summary>
public sealed record User
{
    public int Id { get; init; }

    public Character? Character { get; init; }

    /// <summary>"Name@World" of their first-claimed character, or "a member" when they have none.</summary>
    public string Describe() => this.Character?.NameWithWorld ?? "a member";
}

public sealed record Character
{
    public int Id { get; init; }
    public string Name { get; init; } = "";

    /// <summary>Home world, as the Lodestone shows it.</summary>
    public string World { get; init; } = "";
    public string? LodestoneId { get; init; }

    public string NameWithWorld => $"{this.Name}@{this.World}";
}

public sealed record Duty
{
    public int Id { get; init; }

    /// <summary>Row id in the game's ContentFinderCondition sheet: the Party Finder's own duty id.</summary>
    public int? ExternalId { get; init; }
    public string Name { get; init; } = "";
}

public static class RegistrationStatus
{
    public const string Pending = "pending";
    public const string Accepted = "accepted";
    public const string Declined = "declined";
    public const string Withdrawn = "withdrawn";
}

public sealed record Registration
{
    public int Id { get; init; }

    /// <summary>The slot asked for; null while pending and waiting without a slot (a sync removed it).</summary>
    public int? Position { get; init; }

    public string Status { get; init; } = "";
    public string Job { get; init; } = "";
    public User User { get; init; } = new();
    public Character Character { get; init; } = new();
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? DecidedAt { get; init; }

    /// <summary>Whether the member was seated in the party at the last sync. Only meaningful while accepted; false before any sync.</summary>
    public bool InParty { get; init; }

    public bool IsPending => string.Equals(this.Status, RegistrationStatus.Pending, StringComparison.OrdinalIgnoreCase);
    public bool IsAccepted => string.Equals(this.Status, RegistrationStatus.Accepted, StringComparison.OrdinalIgnoreCase);

    /// <summary>Pending without a slot: it needs one picked when it's accepted.</summary>
    public bool IsWaitingWithoutSlot => this.IsPending && this.Position == null;
}

public sealed record Slot
{
    public int Position { get; init; }

    /// <summary>The slot's party position (<c>MT</c> … <c>R2</c>, see <c>Positions</c>), or null.</summary>
    public string? Label { get; init; }

    public IReadOnlyList<string> AcceptedJobs { get; init; } = [];
    public Registration? Accepted { get; init; }

    /// <summary>Someone without a registration: in the party, as a sync (or opening from the listing) recorded them, or held for by a leader. Never set together with <see cref="Accepted"/>.</summary>
    public Occupant? Occupant { get; init; }

    /// <summary>Taken: an accepted registration or an occupant holds it.</summary>
    public bool IsTaken => this.Accepted != null || this.Occupant != null;

    /// <summary>Who has it: the accepted member's character, or the occupant; null while it's open.</summary>
    public string? Holder => this.Accepted?.Character.NameWithWorld ?? this.Occupant?.NameWithWorld;

    /// <summary>The jobs it takes, e.g. <c>SCH/SGE</c>.</summary>
    public string Jobs() => this.AcceptedJobs.Count == 0 ? "no job" : string.Join("/", this.AcceptedJobs);

    /// <summary>The slot as the plugin shows it, without a number: its position and jobs (<c>H2: SCH/SGE</c>), or the jobs alone.</summary>
    public string Describe() => this.Label is { } label ? $"{label}: {this.Jobs()}" : this.Jobs();

    public bool Takes(string job) => this.AcceptedJobs.Any(j => string.Equals(j, job, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Someone holding a slot without a registration, by character name, home world and job: a party member a sync
/// recorded, or someone a leader held the slot for on tenebris (<see cref="Held"/>), who keeps it until it's freed and
/// is in the party once a sync saw them there (<see cref="InParty"/>). A leader can hold a slot by job alone, so the
/// name and world may be missing.
/// </summary>
public sealed record Occupant(
    string? Name,
    string? World,
    string Job,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Held = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool InParty = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? FlexJobs = null)
{
    [JsonIgnore]
    public bool IsNamed => this.Name != null && this.World != null;

    /// <summary>The jobs a held occupant would swap to (<c>flexJobs</c>), in tank, healer, DPS order; none for the plugin's own.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> OtherJobs => this.FlexJobs ?? [];

    /// <summary>Their job, then <see cref="OtherJobs"/>.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Jobs => [this.Job, .. this.OtherJobs];

    [JsonIgnore]
    public string NameWithWorld => this.IsNamed ? $"{this.Name}@{this.World}" : this.Name ?? $"someone on {DescribeJobs(this.Jobs)}";

    public bool Plays(string? job)
        => job != null && (string.Equals(this.Job, job, StringComparison.OrdinalIgnoreCase)
                           || this.OtherJobs.Any(j => string.Equals(j, job, StringComparison.OrdinalIgnoreCase)));

    /// <summary>"SCH", or "SCH or SGE" for someone who'd swap, as tenebris shows them.</summary>
    public static string DescribeJobs(IEnumerable<string> jobs) => string.Join(" or ", jobs);
}

public sealed record RecruitmentLeader
{
    /// <summary>Null when the leader isn't on tenebris: <see cref="Character"/> then has just a name and world.</summary>
    public User? User { get; init; } = new();

    public Character Character { get; init; } = new();

    [JsonIgnore]
    public bool IsOnTenebris => this.User != null;
}

/// <summary>The token owner's part in a recruitment (<c>yourRole</c>).</summary>
public static class RecruitmentRole
{
    public const string Leader = "leader";
    public const string CoLeader = "coLeader";
}

public static class RecruitmentStatus
{
    public const string Open = "open";
    public const string Closed = "closed";
}

/// <summary>
/// A leader's live Party Finder listing being filled through tenebris (<c>GET /api/plugin/recruitment</c>).
/// A leader has at most one open at a time.
/// </summary>
public sealed record Recruitment
{
    public Guid Id { get; init; }
    public string Title { get; init; } = "";
    public Duty? Duty { get; init; }
    public string? Notes { get; init; }

    /// <summary>The party won't start before this, if set.</summary>
    public DateTimeOffset? EarliestStart { get; init; }

    public string Status { get; init; } = "";

    /// <summary>Every slot has an accepted registration. A full recruitment stays open.</summary>
    public bool Full { get; init; }

    public DateTimeOffset OpenedAt { get; init; }

    /// <summary>When it closes by itself (12 h after opening, or after the earliest start if that's later).</summary>
    public DateTimeOffset ClosesAt { get; init; }

    public DateTimeOffset? ClosedAt { get; init; }
    public int Revision { get; init; }
    public RecruitmentLeader Leader { get; init; } = new();

    /// <summary>The password (1000-9999) of the private listing reserved members join through, or null.</summary>
    public string? Password { get; init; }

    /// <summary>When accepted members were last called in, or null.</summary>
    public DateTimeOffset? CalledInAt { get; init; }

    /// <summary>Members the leader added to co-lead it, in the order they were added. They can do all the leader can but manage co-leaders.</summary>
    public IReadOnlyList<User> CoLeaders { get; init; } = [];

    /// <summary>Whose Party Finder listing it fills, as it was opened with or the last sync saw it; null when neither said.</summary>
    public CharacterName? ListingOwner { get; init; }

    /// <summary>The game's id of the listing it fills, as the plugin last recorded it, or null.</summary>
    public string? ListingId { get; init; }

    /// <summary><see cref="RecruitmentRole.Leader"/> or <see cref="RecruitmentRole.CoLeader"/>: the token owner's part in it.</summary>
    public string YourRole { get; init; } = RecruitmentRole.Leader;

    public IReadOnlyList<Slot> Slots { get; init; } = [];
    public IReadOnlyList<Registration> Registrations { get; init; } = [];

    /// <summary>The leader's own registration (their slot): it can be released, but never blocked.</summary>
    public bool IsLeadersOwn(Registration registration)
        => (registration.User.Id != 0 && registration.User.Id == this.Leader.User?.Id)
           || (registration.Character.Id != 0 && registration.Character.Id == this.Leader.Character.Id);

    /// <summary>The slot at a position, or null when there's none there (or no position is given).</summary>
    public Slot? GetSlot(int? position) => position is { } p ? this.Slots.FirstOrDefault(s => s.Position == p) : null;

    /// <summary>The token owner co-leads it (someone else organised it on tenebris).</summary>
    public bool IsCoLeader => string.Equals(this.YourRole, RecruitmentRole.CoLeader, StringComparison.OrdinalIgnoreCase);

    /// <summary>Closed as of the response: by the leader, or by itself.</summary>
    public bool IsClosed
        => string.Equals(this.Status, RecruitmentStatus.Closed, StringComparison.OrdinalIgnoreCase) || this.ClosedAt != null;

    /// <summary>Also true once <see cref="ClosesAt"/> has passed since the response (tenebris counts it as closed from then on).</summary>
    public bool IsClosedAt(DateTimeOffset now) => this.IsClosed || (this.ClosesAt != default && now >= this.ClosesAt);
}

/// <summary><c>GET /api/plugin/me</c>.</summary>
public sealed record Me
{
    public User User { get; init; } = new();
    public IReadOnlyList<Character> Characters { get; init; } = [];
}

/// <summary>The body of every non-2xx response other than 204 and 304.</summary>
public sealed record ApiError
{
    public string? Error { get; init; }

    /// <summary>On a 422: everything wrong with the request body.</summary>
    public IReadOnlyList<Violation> Violations { get; init; } = [];
}

/// <param name="Path">The request body field, e.g. <c>title</c> or <c>slots[1][0]</c>.</param>
public sealed record Violation(string Path, string Message);

/// <summary>The body of <c>POST /api/plugin/recruitments</c>.</summary>
public sealed record CreateRecruitmentRequest
{
    public string Title { get; init; } = "";

    /// <summary>A ContentFinderCondition row id (the listing's duty id as it is), or null.</summary>
    public int? DutyExternalId { get; init; }

    public string? Notes { get; init; }

    public DateTimeOffset? EarliestStart { get; init; }

    /// <summary>One of the token owner's characters, who leads it; null when <see cref="LeaderCharacter"/> names the party's leader instead.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LeaderCharacterId { get; init; }

    /// <summary>The party's leader in the game when it isn't the token owner: whoever claimed it on tenebris leads it, and the token owner co-leads it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CharacterName? LeaderCharacter { get; init; }

    /// <summary>The slots in order: the jobs each takes, and its position label.</summary>
    public IReadOnlyList<SlotRequest> Slots { get; init; } = [];

    public int LeaderPosition { get; init; }

    public string LeaderJob { get; init; } = "";

    /// <summary>The other members already in the party; each gets a slot of its own after <see cref="Slots"/>.</summary>
    public IReadOnlyList<OccupantRequest> Occupants { get; init; } = [];

    /// <summary>Whose listing it fills: the party's leader in the game, when known.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CharacterName? ListingOwner { get; init; }

    /// <summary>The game's id of the listing, when known (see <see cref="ListingIds"/>).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ListingId { get; init; }
}

/// <summary>The game's Party Finder listing ids, sent to tenebris as strings: they're unsigned 64-bit numbers.</summary>
public static class ListingIds
{
    public static string Format(ulong listingId) => listingId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static string? Format(ulong? listingId) => listingId is { } id and not 0 ? Format(id) : null;
}

/// <summary>A character in the game, by name and home world.</summary>
public sealed record CharacterName(string Name, string World);

/// <summary>A slot to open: the jobs it takes, its position (or null), and whether it's held for whoever plays its jobs.</summary>
public sealed record SlotRequest(
    IReadOnlyList<string> Jobs,
    string? Label = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Held = false);

/// <summary>A member already in the party: their slot takes just their job, with them in it, and an optional position.</summary>
public sealed record OccupantRequest(string Name, string World, string Job, string? Label = null)
{
    public static OccupantRequest Of(Occupant occupant, string? label)
        => new(occupant.Name ?? throw new ArgumentException("Party members in a draft have names."), occupant.World ?? throw new ArgumentException("Party members in a draft have worlds."), occupant.Job, label);
}

/// <summary>The body of <c>POST /api/plugin/recruitment/sync</c>: the listing's seats in game order, omitted ones left out.</summary>
public sealed record SyncRequest
{
    public IReadOnlyList<SyncSeat> Seats { get; init; } = [];

    /// <summary>The game's id of the listing the seats were read from, when the plugin has it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ListingId { get; init; }
}

/// <summary>The body of <c>POST /api/plugin/recruitment/listing</c>: the listing the open recruitment fills now, posted again by its owner.</summary>
public sealed record ListingRequest(string ListingId, CharacterName ListingOwner);

/// <summary><c>GET /api/plugin/recruitments/by-listing</c>: the open recruitments for a listing.</summary>
public sealed record ListingRecruitments
{
    /// <summary>Oldest first: those the token owner may see, or is in the party of.</summary>
    public IReadOnlyList<ListingRecruitment> Recruitments { get; init; } = [];

    /// <summary>There are others for the listing, which the token owner can't see.</summary>
    public bool OthersHidden { get; init; }
}

/// <summary>An open recruitment for a listing, as someone in its party finds it, and whether they can join it.</summary>
public sealed record ListingRecruitment
{
    public const string JoinAsCoLeader = "coLeader";

    public Guid Id { get; init; }
    public string Title { get; init; } = "";
    public Duty? Duty { get; init; }
    public DateTimeOffset? EarliestStart { get; init; }
    public DateTimeOffset OpenedAt { get; init; }
    public RecruitmentLeader Leader { get; init; } = new();
    public IReadOnlyList<User> CoLeaders { get; init; } = [];
    public CharacterName? ListingOwner { get; init; }

    /// <summary>It fills the listing with the id looked up, rather than only one by the same owner.</summary>
    public bool ExactListing { get; init; }

    /// <summary>How many slots it has.</summary>
    public int Slots { get; init; }

    /// <summary>How many of them are taken.</summary>
    public int Taken { get; init; }

    /// <summary><see cref="JoinAsCoLeader"/>, or null when the token owner can't join it (<see cref="WhyNot"/> says why).</summary>
    public string? JoinAs { get; init; }

    public string? WhyNot { get; init; }

    [JsonIgnore]
    public bool CanJoin => string.Equals(this.JoinAs, JoinAsCoLeader, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// One seat: a party member sitting there, open for some jobs, or open for some jobs in a private listing, held for
/// whoever plays them. Exactly one is set.
/// </summary>
public sealed record SyncSeat
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Occupant? Occupant { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Open { get; init; }

    /// <summary>A seat open in a private listing: tenebris holds its slot for whoever plays these jobs.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Held { get; init; }

    /// <summary>The position the slot this seat ends up as takes, or null to leave it as it is.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Label { get; init; }

    /// <summary>The jobs the seat stands for: the occupant's, or the open or held seat's.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Jobs => this.Occupant != null ? [this.Occupant.Job] : this.Open ?? this.Held ?? [];

    public static SyncSeat Seated(Occupant occupant) => new() { Occupant = occupant };

    public static SyncSeat OpenFor(IReadOnlyList<string> jobs) => new() { Open = jobs };

    public static SyncSeat HeldFor(IReadOnlyList<string> jobs) => new() { Held = jobs };
}

/// <summary>The optional body of an accept: the slot to put a registration waiting without one into.</summary>
public sealed record AcceptRequest(int Position);

/// <summary>The body of recording an accepted member on the job they play: their slot then takes it alone.</summary>
public sealed record JobRequest(string Job);

/// <summary>
/// The body of <c>POST /api/plugin/recruitment/held</c>: who a held slot is for, by character name and home world, and
/// who the plugin saw it held for, so tenebris refuses it once the slot is held for someone else.
/// </summary>
public sealed record HeldNameRequest(int Position, string Name, string World, HeldForRequest HeldFor);

/// <summary>Who a slot is held for, as tenebris had them: a name and a world, either missing, and a job.</summary>
public sealed record HeldForRequest(string? Name, string? World, string Job);

/// <summary>
/// The body of <c>POST /api/plugin/recruitment/slots/{position}/occupy</c>: an open slot held for someone, as the
/// website's "Hold it for someone" does: the jobs they'd play (some of the slot's, at least one), and their name and home
/// world only if the leader gives them.
/// </summary>
public sealed record OccupyRequest(IReadOnlyList<string> Jobs, string? Name, string? World);

/// <summary>
/// Keeping a declined member from asking again (the decline's optional body): for some minutes (5 to 1440), or for as
/// long as the recruitment is open (a ban, which also keeps them out of its public chat).
/// </summary>
public sealed record DeclineBlock
{
    public const int MinMinutes = 5;
    public const int MaxMinutes = 1440;

    private DeclineBlock(int? minutes) => this.Minutes = minutes;

    /// <summary>The timeout's length, or null for a ban for the whole recruitment.</summary>
    public int? Minutes { get; }

    public bool IsBan => this.Minutes == null;

    public static DeclineBlock Ban { get; } = new((int?)null);

    public static DeclineBlock ForMinutes(int minutes)
        => minutes is >= MinMinutes and <= MaxMinutes
            ? new DeclineBlock(minutes)
            : throw new ArgumentOutOfRangeException(nameof(minutes), minutes, $"A block lasts {MinMinutes} to {MaxMinutes} minutes.");

    /// <summary>The decline's body: <c>{ "block": { "minutes": 30 } }</c> or <c>{ "block": "recruitment" }</c>.</summary>
    public object ToBody() => this.Minutes is { } minutes ? new { block = new { minutes } } : new { block = "recruitment" };

    /// <summary>"blocked for 30 min", "blocked for 2 h", "banned from this recruitment".</summary>
    public string Describe() => this.Minutes switch
    {
        null => "banned from this recruitment",
        var m when m % 60 == 0 => $"blocked for {m / 60} h",
        var m => $"blocked for {m} min",
    };
}

/// <summary>One entry of <c>POST /api/plugin/recruitment/labels</c>: that slot's position (<c>MT</c> … <c>R2</c>), or null for none.</summary>
public sealed record SlotLabelChange(int Position, string? Label);

/// <summary>The body of <c>POST /api/plugin/recruitment/labels</c>: <c>{ "labels": [ { "position": 0, "label": "OT" } ] }</c>.</summary>
public sealed record SetLabelsRequest(IReadOnlyList<SlotLabelChange> Labels);

/// <summary><c>POST /api/plugin/recruitment/password</c> setting or clearing it: <c>{ "password": "4271" }</c> or <c>{ "password": null }</c>.</summary>
public sealed record SetPasswordRequest(string? Password);

/// <summary><c>POST /api/plugin/recruitment/password</c> asking for a generated one: <c>{ "random": true }</c>.</summary>
public sealed record RandomPasswordRequest
{
    public bool Random { get; init; } = true;
}

/// <summary>The 200 body of <c>POST /api/plugin/recruitment/call-in</c>.</summary>
public sealed record CallInResponse
{
    /// <summary>How many accepted members were messaged (0 when nobody was to be called).</summary>
    public int CalledIn { get; init; }

    public Recruitment Recruitment { get; init; } = new();
}
