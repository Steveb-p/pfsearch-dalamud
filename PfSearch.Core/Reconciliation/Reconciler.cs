using System;
using System.Collections.Generic;
using System.Linq;
using PfSearch.Core.Jobs;
using PfSearch.Core.Model;

namespace PfSearch.Core.Reconciliation;

/// <summary>
/// Turns a recruitment and the leader's current party into the desired state of every slot:
/// <list type="bullet">
/// <item>no accepted registration: <b>open</b> for the slot's accepted jobs;</item>
/// <item>accepted member already in the party: <b>seated</b> (the game seats them, the slot stays theirs);</item>
/// <item>accepted member not in the party yet: <b>reserved</b>, i.e. omitted from the listing.</item>
/// </list>
/// Party members who aren't on the roster (randoms who joined through the listing) take the first open slot that
/// accepts the job they joined as; if none does they're reported as unplaced.
/// <para>
/// A slot's occupant (someone a sync, or opening from the listing, recorded as sitting there without a registration)
/// is seated while they're in the party. One the leader held the slot for on pfsear.ch by name alone (no world) is
/// whoever in the party has that name, on any world; by job alone, whoever in the party plays that job, or one of the
/// others they'd swap to (<see cref="Occupant.FlexJobs"/>), and isn't otherwise accounted for. A name that doesn't match exactly matches nobody: <see cref="HeldIdentity"/> asks the
/// leader instead. As a sync does, accepted members are found first, then occupants by name and world, by name alone,
/// and by job, so a hold never takes someone another slot is for. One the leader held it for who isn't in the party is
/// reserved, like an accepted member. Any other who has left leaves a stale slot: it's treated as an open seat with that slot's
/// jobs, and the result says pfsear.ch wants a sync. Registrations waiting without a slot have no slot, so they change
/// nothing here.
/// </para>
/// <para>
/// The local player is the in-game party leader and owns the listing, but needn't be the pfsear.ch leader: a co-leader
/// runs the listing for a recruitment someone else organised. Without an accepted registration of their own, the local
/// player holds their seat outside the roster too, and is never taken for a random who took an open slot. The pfsear.ch
/// leader is matched like any accepted member: seated when in the party, reserved (omitted) until they join.
/// </para>
/// <para>
/// Once no slot is open but some are reserved, the reserved seats open for their members' jobs instead, in a listing
/// made private with the recruitment's password (<see cref="ReconcileResult.LetInReserved"/>): the party's members
/// can't be invited from another world, so the listing is how they join, and the password keeps everyone else out.
/// </para>
/// </summary>
public static class Reconciler
{
    /// <param name="seatJobs">
    /// The job each party member's seat records in the listing ("Name@World" → job, see
    /// <see cref="PfSearchFreshness.SeatJobsOf(IEnumerable{Drafting.ListingSeat}, IReadOnlyList{Drafting.SeatedMember})"/>), where known.
    /// </param>
    public static ReconcileResult Compute(Recruitment recruitment, IReadOnlyList<PartyMember> party, IReadOnlyDictionary<string, string>? seatJobs = null)
    {
        if (seatJobs != null)
        {
            party = party.Select(m => seatJobs.TryGetValue(m.NameWithWorld.ToLowerInvariant(), out var seatJob) ? m with { SeatJob = seatJob } : m).ToList();
        }

        var warnings = new List<string>();
        var syncHints = new List<string>();
        var matched = new HashSet<PartyMember>(ReferenceEqualityComparer.Instance);
        var slots = new List<DesiredSlot>();

        if (recruitment.IsClosed)
        {
            warnings.Add("This recruitment is closed in pfsear.ch.");
        }

        var ordered = recruitment.Slots.OrderBy(s => s.Position).ToList();
        var holders = Holders(ordered, party, matched);
        foreach (var slot in ordered)
        {
            var accepted = slot.Accepted is { IsAccepted: true } ? slot.Accepted : null;
            string? staleOccupant = null;
            if (accepted == null && slot.Occupant is { } occupant)
            {
                if (holders.GetValueOrDefault(slot.Position) is { } seated)
                {
                    var job = OccupantJob(occupant, seated);
                    slots.Add(new DesiredSlot
                    {
                        Position = slot.Position,
                        Label = slot.Label,
                        Kind = SlotKind.Seated,
                        AcceptedJobs = slot.AcceptedJobs,
                        Mask = MaskForJob(job),
                        MemberName = occupant.Name ?? seated.Name,
                        MemberWorld = occupant.World ?? seated.World,
                        MemberJob = job,
                        CurrentJob = seated.JobCode,
                        MemberFlexJobs = occupant.Jobs.Where(j => !string.Equals(j, job, StringComparison.OrdinalIgnoreCase)).ToList(),
                        IsOccupant = true,
                    });
                    continue;
                }

                if (occupant.Held)
                {
                    slots.Add(new DesiredSlot
                    {
                        Position = slot.Position,
                        Label = slot.Label,
                        Kind = SlotKind.Reserved,
                        AcceptedJobs = slot.AcceptedJobs,
                        Mask = PartyFinderSlotMask.Omitted,
                        MemberName = occupant.Name,
                        MemberWorld = occupant.World,
                        MemberJob = occupant.Job,
                        MemberFlexJobs = occupant.OtherJobs,
                        IsOccupant = true,
                    });
                    continue;
                }

                staleOccupant = occupant.NameWithWorld;
                syncHints.Add($"{occupant.NameWithWorld} ({occupant.Job}) left the party, but pfsear.ch still has them in {slot.Name}; it's treated as open. Update pfsear.ch from the game to sync it.");
            }

            if (accepted == null)
            {
                var mask = PartyFinderSlotMask.ForJobs(slot.AcceptedJobs, out var unknown);
                if (unknown.Count > 0)
                {
                    warnings.Add($"{DesiredSlot.Sentence(slot.Name)} lists job codes the plugin doesn't know: {string.Join(", ", unknown)}.");
                }

                if (mask == PartyFinderSlotMask.Omitted)
                {
                    warnings.Add($"{DesiredSlot.Sentence(slot.Name)} accepts no job the plugin knows, so it can't be opened in the Party Finder.");
                }

                slots.Add(new DesiredSlot
                {
                    Position = slot.Position,
                    Label = slot.Label,
                    Kind = SlotKind.Open,
                    AcceptedJobs = slot.AcceptedJobs,
                    Mask = mask,
                    StaleOccupant = staleOccupant,
                });
                continue;
            }

            var character = accepted.Character;
            var member = holders.GetValueOrDefault(slot.Position);
            slots.Add(new DesiredSlot
            {
                Position = slot.Position,
                Label = slot.Label,
                Kind = member != null ? SlotKind.Seated : SlotKind.Reserved,
                AcceptedJobs = slot.AcceptedJobs,
                Mask = member != null ? MaskForJob(accepted.Job) : PartyFinderSlotMask.Omitted,
                MemberName = character.Name,
                MemberWorld = character.World,
                MemberJob = accepted.Job,
                CurrentJob = member?.JobCode,
                MemberFlexJobs = accepted.FlexJobs,
                RegistrationId = accepted.Id,
                IsRosterMember = true,
            });
        }

        // Party members not on the roster took an open slot through the listing (or were invited). Give each the
        // first open slot accepting their job, in party order, which is also the order the game seats them in.
        var unplaced = new List<PartyMember>();
        var outside = new List<PartyMember>();

        // Whoever runs the listing is seated whether or not pfsear.ch gave them a slot.
        foreach (var member in party.Where(m => m.IsLocalPlayer && !matched.Contains(m)))
        {
            matched.Add(member);
            outside.Add(member);
        }

        foreach (var member in party.Where(m => !matched.Contains(m)))
        {
            var index = member.HoldsSeatAs == null
                ? -1
                : slots.FindIndex(s => s.Kind == SlotKind.Open && PartyFinderSlotMask.Accepts(s.Mask, member.HoldsSeatAs));
            if (index < 0)
            {
                unplaced.Add(member);
                warnings.Add($"{member.NameWithWorld} ({member.HoldsSeatAs ?? "non-combat job"}) is in the party but not on the roster, and no open slot accepts that job.");
                continue;
            }

            slots[index] = slots[index] with
            {
                Kind = SlotKind.Seated,
                Mask = MaskForJob(member.HoldsSeatAs!),
                MemberName = member.Name,
                MemberWorld = member.World,
                MemberJob = member.HoldsSeatAs,
                CurrentJob = member.JobCode,
                IsRosterMember = false,
            };
        }

        var self = party.FirstOrDefault(m => m.IsLocalPlayer);
        var leader = recruitment.Leader.Character;
        if (self != null && !recruitment.IsCoLeader && !string.IsNullOrEmpty(leader.Name) && !self.IsCharacter(leader.Name, leader.World))
        {
            // A co-leader is expected to be someone else; the leader on another character isn't.
            warnings.Add($"You're logged in as {self.NameWithWorld}, but this recruitment's leader character is {leader.NameWithWorld}, so that slot stays reserved for it.");
        }

        var letIn = slots.Any(s => s.Kind == SlotKind.Reserved) && slots.All(s => s.Kind != SlotKind.Open);
        if (letIn)
        {
            for (var i = 0; i < slots.Count; i++)
            {
                if (slots[i].Kind == SlotKind.Reserved)
                {
                    slots[i] = slots[i] with { Mask = slots[i].JoinMask };
                }
            }

            if (ListingPassword.ToNumber(recruitment.Password) == null)
            {
                warnings.Add("Only reserved members are left to join, through a private listing with the recruitment's password, and it has none: "
                             + "generate or set one first, then call them in.");
            }
        }

        return new ReconcileResult(slots, unplaced, warnings, outside, syncHints, letIn);
    }

    /// <summary>
    /// Who in the party sits in which slot, by position, as a sync finds them: accepted members first, then occupants
    /// by name and world, by name alone, and by job alone (never the local player), each into the first slot they fit.
    /// </summary>
    private static Dictionary<int, PartyMember> Holders(IReadOnlyList<Slot> slots, IReadOnlyList<PartyMember> party, HashSet<PartyMember> matched)
    {
        var holders = new Dictionary<int, PartyMember>();
        var accepted = slots.Where(s => s.Accepted is { IsAccepted: true }).ToList();
        var occupied = slots.Where(s => s.Accepted is not { IsAccepted: true } && s.Occupant != null).ToList();

        Seat(accepted, (s, m) => m.IsCharacter(s.Accepted!.Character.Name, s.Accepted.Character.World));
        Seat(occupied.Where(s => s.Occupant!.IsNamed), (s, m) => m.IsCharacter(s.Occupant!.Name!, s.Occupant.World!));
        Seat(occupied.Where(s => s.Occupant is { IsNamed: false, Name: not null }), (s, m) => m.HasName(s.Occupant!.Name!));
        Seat(occupied.Where(s => s.Occupant!.Name == null), (s, m) => !m.IsLocalPlayer && s.Occupant!.Plays(m.HoldsSeatAs));
        return holders;

        void Seat(IEnumerable<Slot> candidates, Func<Slot, PartyMember, bool> fits)
        {
            foreach (var slot in candidates)
            {
                if (party.FirstOrDefault(m => !matched.Contains(m) && fits(slot, m)) is { } member)
                {
                    matched.Add(member);
                    holders[slot.Position] = member;
                }
            }
        }
    }

    /// <summary>
    /// The job a sync or a leader recorded them on, until a leader says they swapped (<see cref="JobSwap"/>). Before a
    /// sync has seen them, it's only what the slot was held for: the job they joined as goes first, then their current one.
    /// </summary>
    private static string OccupantJob(Occupant occupant, PartyMember seated)
        => JobSwap.IsRecorded(occupant) ? occupant.Job : seated.HoldsSeatAs ?? occupant.Job;

    private static ulong MaskForJob(string code)
        => JobCatalog.TryGetByCode(code, out var job) ? 1UL << job.SlotBit : PartyFinderSlotMask.Omitted;
}
