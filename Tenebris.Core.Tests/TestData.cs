using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;

namespace Tenebris.Core.Tests;

/// <summary>Builders for recruitments and parties, shaped like docs/plugin-api.md.</summary>
internal static class TestData
{
    public static readonly Guid RecruitmentId = Guid.Parse("9f1c2a4e-6b7d-4e1f-8a3c-2d5e7f9a1b3c");

    /// <summary>A different recruitment, opened after <see cref="RecruitmentId"/> closed.</summary>
    public static readonly Guid OtherRecruitmentId = Guid.Parse("4d2e8b61-0a7c-4f3e-b5d9-1c6a8e2f7b40");

    public static string ETag(int revision) => $"\"{RecruitmentId}-{revision}\"";

    public static string OtherETag(int revision) => $"\"{OtherRecruitmentId}-{revision}\"";

    public static readonly string[] Tanks = ["PLD", "WAR", "DRK", "GNB"];
    public static readonly string[] Healers = ["WHM", "SCH", "AST", "SGE"];
    public static readonly string[] PureHealers = ["WHM", "AST"];
    public static readonly string[] Melee = ["MNK", "DRG", "NIN", "SAM", "RPR", "VPR"];
    public static readonly string[] Ranged = ["BRD", "MCH", "DNC"];
    public static readonly string[] Casters = ["BLM", "SMN", "RDM", "PCT"];

    public static Character Leader { get; } = new() { Id = 3, Name = "Tessa Ulmo", World = "Twintania", LodestoneId = "12345678" };

    public static PartyMember LeaderInParty(string job = "PLD") => new(Leader.Name, Leader.World, job, IsLocalPlayer: true);

    public static Character Char(int id, string name, string world = "Omega") => new() { Id = id, Name = name, World = world };

    public static Registration Accepted(int id, int position, Character character, string job)
        => new()
        {
            Id = id,
            Position = position,
            Status = RegistrationStatus.Accepted,
            Job = job,
            User = new User { Id = 100 + id, Character = character },
            Character = character,
            CreatedAt = DateTimeOffset.Parse("2026-10-31T18:00:00+00:00"),
            DecidedAt = DateTimeOffset.Parse("2026-10-31T18:05:00+00:00"),
        };

    public static Slot OpenSlot(int position, params string[] jobs) => new() { Position = position, AcceptedJobs = jobs };

    public static Slot TakenSlot(int position, string[] jobs, Registration accepted) => new() { Position = position, AcceptedJobs = jobs, Accepted = accepted };

    /// <summary>A standard open 8-slot recruitment: leader (PLD) in slot 1, everything else open.</summary>
    public static Recruitment OpenRecruitment(params Slot[] overrides)
    {
        var slots = new List<Slot>
        {
            TakenSlot(0, Tanks, Accepted(1, 0, Leader, "PLD")),
            OpenSlot(1, Tanks),
            OpenSlot(2, PureHealers),
            OpenSlot(3, "SCH", "SGE"),
            OpenSlot(4, Melee),
            OpenSlot(5, Melee),
            OpenSlot(6, Ranged),
            OpenSlot(7, Casters),
        };
        foreach (var slot in overrides)
        {
            slots[slots.FindIndex(s => s.Position == slot.Position)] = slot;
        }

        return new Recruitment
        {
            Id = RecruitmentId,
            Title = "FRU prog, P3 onwards",
            Status = RecruitmentStatus.Open,
            Revision = 17,
            OpenedAt = DateTimeOffset.Parse("2026-11-03T17:40:00+00:00"),
            ClosesAt = DateTimeOffset.Parse("2026-11-04T07:00:00+00:00"),
            Leader = new RecruitmentLeader { User = new User { Id = 1, Character = Leader }, Character = Leader },
            Slots = slots,
            Registrations = slots.Where(s => s.Accepted != null).Select(s => s.Accepted!).ToList(),
        };
    }
}
