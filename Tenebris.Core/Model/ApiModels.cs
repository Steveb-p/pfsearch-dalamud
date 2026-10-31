using System;
using System.Collections.Generic;

namespace Tenebris.Core.Model;

// Shapes from docs/plugin-api.md in the tenebris repository. Property names are camelCase on the wire;
// TenebrisJson.Options maps them. Collections default to empty so a missing array never surfaces as null.

public sealed record User
{
    public int Id { get; init; }
    public string DisplayName { get; init; } = "";
}

public sealed record Character
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public string World { get; init; } = "";
    public string? LodestoneId { get; init; }

    public string NameWithWorld => $"{this.Name}@{this.World}";
}

public sealed record Duty
{
    public int Id { get; init; }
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
    public int Position { get; init; }
    public string Status { get; init; } = "";
    public string Job { get; init; } = "";
    public User User { get; init; } = new();
    public Character Character { get; init; } = new();
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? DecidedAt { get; init; }

    public bool IsPending => string.Equals(this.Status, RegistrationStatus.Pending, StringComparison.OrdinalIgnoreCase);
    public bool IsAccepted => string.Equals(this.Status, RegistrationStatus.Accepted, StringComparison.OrdinalIgnoreCase);
}

public sealed record Slot
{
    public int Position { get; init; }
    public IReadOnlyList<string> AcceptedJobs { get; init; } = [];
    public Registration? Accepted { get; init; }
}

public sealed record RunLeader
{
    public User User { get; init; } = new();
    public Character Character { get; init; } = new();
}

public static class RunStatus
{
    public const string Open = "open";
    public const string Cancelled = "cancelled";
}

public sealed record Run
{
    public int Id { get; init; }
    public string Title { get; init; } = "";
    public Duty? Duty { get; init; }
    public DateTimeOffset StartsAt { get; init; }
    public string Status { get; init; } = "";
    public int Revision { get; init; }
    public RunLeader Leader { get; init; } = new();
    public IReadOnlyList<Slot> Slots { get; init; } = [];
    public IReadOnlyList<Registration> Registrations { get; init; } = [];

    public bool IsCancelled => string.Equals(this.Status, RunStatus.Cancelled, StringComparison.OrdinalIgnoreCase);
}

/// <summary>An entry of <c>GET /api/plugin/runs</c>: a run without slots or registrations.</summary>
public sealed record RunSummary
{
    public int Id { get; init; }
    public string Title { get; init; } = "";
    public Duty? Duty { get; init; }
    public DateTimeOffset StartsAt { get; init; }
    public string Status { get; init; } = "";
    public int Revision { get; init; }
    public int PendingCount { get; init; }
}

/// <summary><c>GET /api/plugin/me</c>.</summary>
public sealed record Me
{
    public User User { get; init; } = new();
    public IReadOnlyList<Character> Characters { get; init; } = [];
}

/// <summary>The body of every non-2xx response other than 304.</summary>
public sealed record ApiError
{
    public string? Error { get; init; }
}
