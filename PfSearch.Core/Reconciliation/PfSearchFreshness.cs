using System;
using System.Collections.Generic;
using System.Linq;
using PfSearch.Core.Drafting;
using PfSearch.Core.Jobs;
using PfSearch.Core.Model;

namespace PfSearch.Core.Reconciliation;

public enum StaleKind
{
    /// <summary>Someone not on the roster sits in a slot pfsear.ch shows open.</summary>
    JoinedOpenSlot,

    /// <summary>In the party, not on the roster, and no open slot takes their job: pfsear.ch has no slot for them.</summary>
    NoSlot,

    /// <summary>An accepted member, or someone the slot is held for, is in the party, but pfsear.ch says not joined yet (<c>inParty</c> false).</summary>
    NotJoinedOnPfSearch,

    /// <summary>An accepted member, or someone the slot is held for, isn't in the party, but pfsear.ch says they are (<c>inParty</c> true).</summary>
    LeftOnPfSearch,

    /// <summary>An occupant left the party; pfsear.ch still shows them in their slot.</summary>
    OccupantLeft,

    /// <summary>An accepted member sits in the party on a job their slot doesn't take: they hold another seat than pfsear.ch has.</summary>
    OtherSeat,
}

/// <summary>One way pfsear.ch is behind the game.</summary>
/// <param name="Short">For a notification: "Mina Vari joined".</param>
/// <param name="Key">Stable identity, to notify once per difference.</param>
/// <param name="Correction">What fixes it when a sync can't: recording an accepted member on the job they sit on.</param>
public sealed record StaleChange(StaleKind Kind, int? Position, string Description, string Short, string Key, JobCorrection? Correction = null)
{
    /// <summary>For someone pfsear.ch has no slot for: the slots held for someone not in the party who may be them.</summary>
    public IReadOnlyList<HeldIdentity> Identities { get; init; } = [];

    /// <summary>Someone joined, and a sync records them.</summary>
    public bool IsJoin => this.Kind is StaleKind.JoinedOpenSlot or StaleKind.NoSlot or StaleKind.NotJoinedOnPfSearch;

    /// <summary>Someone left, and a sync records it.</summary>
    public bool IsLeave => this.Kind is StaleKind.LeftOnPfSearch or StaleKind.OccupantLeft;

    /// <summary>The held slots their name fits, to ask the leader about.</summary>
    public IEnumerable<HeldIdentity> LikelyIdentities => this.Identities.Where(i => i.Likely);
}

/// <summary>
/// Recording an accepted member on the job their seat records, which their slot then takes alone (a sync keeps an
/// accepted member's slot as it is). Sent only once the leader confirms.
/// </summary>
/// <param name="Slot">"H2", or "the SCH/SGE slot".</param>
/// <param name="SlotJobs">What the slot takes now: "SCH".</param>
public sealed record JobCorrection(int RegistrationId, string Name, string Job, string Slot, string SlotJobs);

/// <summary>Whether pfsear.ch is up to date with the party in game: what a sync would change.</summary>
public sealed record PfSearchFreshness(IReadOnlyList<StaleChange> Changes)
{
    public bool UpToDate => this.Changes.Count == 0;

    /// <param name="result">The reconciler's result for this recruitment and the party.</param>
    /// <param name="seatJobs">
    /// The job each party member's seat records in the listing ("Name@World" → job), where the source tells who sits
    /// where; used to spot an accepted member sitting on another job than their slot takes. Empty when unknown: their
    /// current job isn't used, since people switch job after joining.
    /// </param>
    public static PfSearchFreshness Compare(Recruitment recruitment, ReconcileResult result, IReadOnlyDictionary<string, string>? seatJobs = null)
    {
        var slots = recruitment.Slots.ToDictionary(s => s.Position);
        IReadOnlyList<HeldIdentity> HeldFor(string name, string world) => HeldIdentity.Candidates(name, world, result.Slots);

        var changes = new List<StaleChange>();
        foreach (var desired in result.Slots.OrderBy(s => s.Position))
        {
            var slot = slots.GetValueOrDefault(desired.Position);
            var name = desired.MemberNameWithWorld;
            switch (desired.Kind)
            {
                case SlotKind.Seated when !desired.IsRosterMember && !desired.IsOccupant:
                    changes.Add(new StaleChange(StaleKind.JoinedOpenSlot, desired.Position,
                        $"{name} ({desired.MemberJob}) joined into {slot?.Name ?? "an open slot"}; pfsear.ch still shows it open",
                        $"{desired.MemberName} joined", $"joined|{name}|{desired.Position}")
                    {
                        Identities = HeldFor(desired.MemberName!, desired.MemberWorld!),
                    });
                    break;

                case SlotKind.Seated when desired.IsOccupant && slot?.Occupant is { Held: true, InParty: false }:
                    changes.Add(new StaleChange(StaleKind.NotJoinedOnPfSearch, desired.Position,
                        $"{name}{At(desired)} is in the party; pfsear.ch says not joined yet",
                        $"{desired.MemberName} is in the party", $"not-joined|{name}"));
                    break;

                case SlotKind.Seated when desired.IsRosterMember && slot?.Accepted is { } accepted:
                    if (!accepted.InParty)
                    {
                        changes.Add(new StaleChange(StaleKind.NotJoinedOnPfSearch, desired.Position,
                            $"{name}{At(desired)} is in the party; pfsear.ch says not joined yet",
                            $"{desired.MemberName} is in the party", $"not-joined|{name}"));
                    }

                    if (seatJobs != null && seatJobs.TryGetValue(name!.ToLowerInvariant(), out var seatJob)
                        && !slot.Takes(seatJob))
                    {
                        var slotJobs = PartyFinderSlotMask.DescribeCodes(slot.AcceptedJobs);
                        changes.Add(new StaleChange(StaleKind.OtherSeat, desired.Position,
                            $"{name} sits in the party as {seatJob}, which {(slot.Label != null ? $"{slot.Label} ({slotJobs})" : slot.Name)} doesn't take; pfsear.ch has them there as {accepted.Job}",
                            $"{desired.MemberName} is on {seatJob}", $"other-seat|{name}|{seatJob}",
                            new JobCorrection(accepted.Id, name, seatJob, slot.Name, slotJobs)));
                    }

                    break;

                case SlotKind.Reserved when slot?.Accepted is { InParty: true } || slot?.Occupant is { Held: true, InParty: true }:
                    changes.Add(new StaleChange(StaleKind.LeftOnPfSearch, desired.Position,
                        $"{desired.Member}{At(desired)} isn't in the party; pfsear.ch says they are",
                        $"{desired.MemberName ?? desired.Member} left", $"left|{desired.Member}"));
                    break;

                case SlotKind.Open when desired.StaleOccupant != null:
                    changes.Add(new StaleChange(StaleKind.OccupantLeft, desired.Position,
                        $"{desired.StaleOccupant} left the party; pfsear.ch still shows them in {slot?.Name ?? "a slot"}",
                        $"{slot?.Occupant?.Name ?? desired.StaleOccupant} left", $"occupant-left|{desired.StaleOccupant}"));
                    break;
            }
        }

        foreach (var member in result.UnplacedMembers)
        {
            changes.Add(new StaleChange(StaleKind.NoSlot, null,
                $"{member.NameWithWorld} ({member.HoldsSeatAs ?? "non-combat job"}) is in the party, but pfsear.ch has no slot for them",
                $"{member.Name} joined", $"no-slot|{member.NameWithWorld}")
            {
                Identities = HeldFor(member.Name, member.World),
            });
        }

        return new PfSearchFreshness(changes);
    }

    private static string At(DesiredSlot slot) => slot.Label != null ? $" ({slot.Label})" : "";

    /// <summary>"H2 (SCH/SGE)", or "The SCH/SGE slot".</summary>
    /// <summary>"Name@World" (lower case) → the job their seat records, for the members a listing places by content id.</summary>
    public static IReadOnlyDictionary<string, string> SeatJobsOf(IEnumerable<ListingSeat> seats, IReadOnlyList<SeatedMember> party)
    {
        var byId = party.Where(m => m.ContentId != 0).GroupBy(m => m.ContentId).ToDictionary(g => g.Key, g => g.First());
        var jobs = new Dictionary<string, string>();
        foreach (var seat in seats)
        {
            if (byId.TryGetValue(seat.MemberContentId, out var member) && SeatJob.FromMask(member, seat.Mask) is { FromListing: true, Job: { } job })
            {
                jobs[member.NameWithWorld.ToLowerInvariant()] = job;
            }
        }

        return jobs;
    }

    /// <summary>The same from a received listing: only its details say who sits where (content ids).</summary>
    public static IReadOnlyDictionary<string, string> SeatJobsOf(CapturedListing listing, IReadOnlyList<SeatedMember> party)
    {
        var byId = party.Where(m => m.ContentId != 0).GroupBy(m => m.ContentId).ToDictionary(g => g.Key, g => g.First());
        var jobs = new Dictionary<string, string>();
        foreach (var seat in listing.ShownSeats())
        {
            if (seat.MemberContentId != 0 && byId.TryGetValue(seat.MemberContentId, out var member)
                && SeatJob.FromClassJob(member, seat.JobPresentClassJobId) is { FromListing: true, Job: { } job })
            {
                jobs[member.NameWithWorld.ToLowerInvariant()] = job;
            }
        }

        return jobs;
    }
}
