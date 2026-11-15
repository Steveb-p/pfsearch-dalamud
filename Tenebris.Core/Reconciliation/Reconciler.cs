using System;
using System.Collections.Generic;
using System.Linq;
using Tenebris.Core.Jobs;
using Tenebris.Core.Model;

namespace Tenebris.Core.Reconciliation;

/// <summary>
/// Turns a recruitment and the leader's current party into the desired state of every slot:
/// <list type="bullet">
/// <item>no accepted registration: <b>open</b> for the slot's accepted jobs;</item>
/// <item>accepted member already in the party: <b>seated</b> (the game seats them, the slot stays theirs);</item>
/// <item>accepted member not in the party yet: <b>reserved</b>, i.e. omitted from the listing.</item>
/// </list>
/// Party members who aren't on the roster (randoms who joined through the listing) take the first open slot that
/// accepts their current job; if none does they're reported as unplaced.
/// <para>
/// A slot's occupant (someone a sync, or opening from the listing, recorded as sitting there without a registration)
/// is seated while they're in the party. One the leader held the slot for on tenebris by job alone is whoever in the
/// party plays that job and isn't otherwise accounted for. One the leader held it for who isn't in the party is reserved,
/// like an accepted member. Any other who has left leaves a stale slot: it's treated as an open seat with that slot's
/// jobs, and the result says tenebris wants a sync. Registrations waiting without a slot have no slot, so they change
/// nothing here.
/// </para>
/// <para>
/// The local player is the in-game party leader and owns the listing, but needn't be the tenebris leader: a co-leader
/// runs the listing for a recruitment someone else organised. Without an accepted registration of their own, the local
/// player holds their seat outside the roster too, and is never taken for a random who took an open slot. The tenebris
/// leader is matched like any accepted member: seated when in the party, reserved (omitted) until they join.
/// </para>
/// </summary>
public static class Reconciler
{
    public static ReconcileResult Compute(Recruitment recruitment, IReadOnlyList<PartyMember> party)
    {
        var warnings = new List<string>();
        var syncHints = new List<string>();
        var matched = new HashSet<PartyMember>(ReferenceEqualityComparer.Instance);
        var slots = new List<DesiredSlot>();

        if (recruitment.IsClosed)
        {
            warnings.Add("This recruitment is closed in tenebris.");
        }

        var roster = recruitment.Slots.Where(s => s.Accepted is { IsAccepted: true }).Select(s => s.Accepted!.Character).ToList();
        foreach (var slot in recruitment.Slots.OrderBy(s => s.Position))
        {
            var accepted = slot.Accepted is { IsAccepted: true } ? slot.Accepted : null;
            string? staleOccupant = null;
            if (accepted == null && slot.Occupant is { } occupant)
            {
                var seated = occupant.IsNamed
                    ? party.FirstOrDefault(m => !matched.Contains(m) && m.IsCharacter(occupant.Name!, occupant.World!))
                    : party.FirstOrDefault(m => !matched.Contains(m)
                        && !m.IsLocalPlayer
                        && !roster.Any(c => m.IsCharacter(c.Name, c.World))
                        && string.Equals(m.JobCode, occupant.Job, StringComparison.OrdinalIgnoreCase));
                if (seated != null)
                {
                    matched.Add(seated);
                    slots.Add(new DesiredSlot
                    {
                        Position = slot.Position,
                        Kind = SlotKind.Seated,
                        AcceptedJobs = slot.AcceptedJobs,
                        Mask = MaskForJob(seated.JobCode ?? occupant.Job),
                        MemberName = occupant.Name ?? seated.Name,
                        MemberWorld = occupant.World ?? seated.World,
                        MemberJob = seated.JobCode ?? occupant.Job,
                        IsOccupant = true,
                    });
                    continue;
                }

                if (occupant.Held)
                {
                    slots.Add(new DesiredSlot
                    {
                        Position = slot.Position,
                        Kind = SlotKind.Reserved,
                        AcceptedJobs = slot.AcceptedJobs,
                        Mask = PartyFinderSlotMask.Omitted,
                        MemberName = occupant.Name,
                        MemberWorld = occupant.World,
                        MemberJob = occupant.Job,
                        IsOccupant = true,
                    });
                    continue;
                }

                staleOccupant = occupant.NameWithWorld;
                syncHints.Add($"{occupant.NameWithWorld} ({occupant.Job}) left the party, but tenebris still has them in slot {Label(slot.Position)}; it's treated as open. Update tenebris from the game to sync it.");
            }

            if (accepted == null)
            {
                var mask = PartyFinderSlotMask.ForJobs(slot.AcceptedJobs, out var unknown);
                if (unknown.Count > 0)
                {
                    warnings.Add($"Slot {Label(slot.Position)} lists job codes the plugin doesn't know: {string.Join(", ", unknown)}.");
                }

                if (mask == PartyFinderSlotMask.Omitted)
                {
                    warnings.Add($"Slot {Label(slot.Position)} accepts no job the plugin knows, so it can't be opened in the Party Finder.");
                }

                slots.Add(new DesiredSlot
                {
                    Position = slot.Position,
                    Kind = SlotKind.Open,
                    AcceptedJobs = slot.AcceptedJobs,
                    Mask = mask,
                    StaleOccupant = staleOccupant,
                });
                continue;
            }

            var character = accepted.Character;
            var member = party.FirstOrDefault(m => !matched.Contains(m) && m.IsCharacter(character.Name, character.World));
            if (member != null)
            {
                matched.Add(member);
                if (member.JobCode != null && !string.Equals(member.JobCode, accepted.Job, StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add($"{character.NameWithWorld} is on {member.JobCode} in game but registered for slot {Label(slot.Position)} as {accepted.Job}.");
                }
            }

            slots.Add(new DesiredSlot
            {
                Position = slot.Position,
                Kind = member != null ? SlotKind.Seated : SlotKind.Reserved,
                AcceptedJobs = slot.AcceptedJobs,
                Mask = member != null ? MaskForJob(accepted.Job) : PartyFinderSlotMask.Omitted,
                MemberName = character.Name,
                MemberWorld = character.World,
                MemberJob = accepted.Job,
                RegistrationId = accepted.Id,
                IsRosterMember = true,
            });
        }

        // Party members not on the roster took an open slot through the listing (or were invited). Give each the
        // first open slot accepting their job, in party order, which is also the order the game seats them in.
        var unplaced = new List<PartyMember>();
        var outside = new List<PartyMember>();

        // Whoever runs the listing is seated whether or not tenebris gave them a slot.
        foreach (var member in party.Where(m => m.IsLocalPlayer && !matched.Contains(m)))
        {
            matched.Add(member);
            outside.Add(member);
        }

        foreach (var member in party.Where(m => !matched.Contains(m)))
        {
            var index = member.JobCode == null
                ? -1
                : slots.FindIndex(s => s.Kind == SlotKind.Open && PartyFinderSlotMask.Accepts(s.Mask, member.JobCode));
            if (index < 0)
            {
                unplaced.Add(member);
                warnings.Add($"{member.NameWithWorld} ({member.JobCode ?? "non-combat job"}) is in the party but not on the roster, and no open slot accepts that job.");
                continue;
            }

            slots[index] = slots[index] with
            {
                Kind = SlotKind.Seated,
                Mask = MaskForJob(member.JobCode!),
                MemberName = member.Name,
                MemberWorld = member.World,
                MemberJob = member.JobCode,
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

        return new ReconcileResult(slots, unplaced, warnings, outside, syncHints);
    }

    /// <summary>One-based, as the game and tenebris' UI number slots.</summary>
    public static string Label(int position) => (position + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static ulong MaskForJob(string code)
        => JobCatalog.TryGetByCode(code, out var job) ? 1UL << job.SlotBit : PartyFinderSlotMask.Omitted;
}
