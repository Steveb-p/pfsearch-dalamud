using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace PfSearch.Core.Model;

/// <summary>What someone asked whether they can make it said (<c>answer</c>).</summary>
public static class InvitationAnswer
{
    public const string Waiting = "waiting";
    public const string Tentative = "tentative";
    public const string Confirmed = "coming";
    public const string Declined = "declined";

    /// <summary>A leader stopped holding their slot, which they can still take while it's open.</summary>
    public const string Freed = "freed";
}

/// <summary>Someone the leader asked whether they can make it, about the slot held for them.</summary>
public sealed record Invitation
{
    public int Id { get; init; }

    /// <summary>The slot they were asked about, or null once it's gone.</summary>
    public int? Position { get; init; }

    public string? Name { get; init; }
    public string? World { get; init; }

    /// <summary>One of <see cref="InvitationAnswer"/>.</summary>
    public string Answer { get; init; } = InvitationAnswer.Waiting;

    /// <summary>The answers a leader can record for them now.</summary>
    public IReadOnlyList<string> Choices { get; init; } = [];

    /// <summary>Their slot isn't held for them any more.</summary>
    [JsonIgnore]
    public bool IsLetGo => this.Is(InvitationAnswer.Declined) || this.Is(InvitationAnswer.Freed);

    /// <summary>"Ann Smith", or "someone" when the leader didn't say who.</summary>
    [JsonIgnore]
    public string Who => this.Name ?? "someone";

    public bool Is(string answer) => string.Equals(this.Answer, answer, StringComparison.OrdinalIgnoreCase);

    /// <summary>The one about a slot: of whoever has it, or, while it's open, of who it was held for last.</summary>
    public static Invitation? For(Slot slot, IReadOnlyList<Invitation> invitations)
        => invitations.LastOrDefault(i => i.Position == slot.Position && i.IsLetGo != slot.IsTaken);
}

/// <summary>The body of <c>POST /api/plugin/invitations/{id}/answer</c>.</summary>
public sealed record AnswerRequest(string Answer);
