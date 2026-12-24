using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Tenebris.Core.Drafting;
using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;

namespace Tenebris.Game;

/// <summary>What writing a saved party's seats into Recruitment Criteria did: an error, or the seats as written.</summary>
internal sealed record SavedPartyWrite(string? Error, IReadOnlyList<SeatAssignment> Seats, IReadOnlyList<string> Warnings);

/// <summary>
/// Writes a saved party's seats into the Recruitment Criteria window the leader has open, as its slot settings would:
/// the party's seats as the game has them, a seat omitted for each member coming, and the rest open. Never presses
/// Recruit Members: the leader checks the window and posts it. Framework thread.
/// </summary>
internal sealed class SavedPartyListingWriter(IGameGui gameGui, PartySnapshotProvider partyProvider, Configuration config)
{
    /// <summary>Whether the window is open for the local player's own party (or alone): the only time the seats can be set up.</summary>
    public unsafe bool CanSetUp(out PartySnapshot party, out int seatCount)
    {
        party = partyProvider.Capture();
        seatCount = 0;
        var agent = AgentLookingForGroup.Instance();
        if (!party.IsLoggedIn || !GameUi.IsAddonOpen(gameGui, PartyFinderUi.ConditionAddon) || agent == null)
        {
            return false;
        }

        seatCount = agent->StoredRecruitmentInfo.NumberOfGroups > 1 ? 0 : agent->StoredRecruitmentInfo.NumberOfSlotsInMainParty;
        return !party.IsInParty || party.IsLocalPlayerLeader;
    }

    public SavedPartyListingPlan Plan(SavedParty saved, IEnumerable<int>? coming, IEnumerable<int> guests)
        => this.CanSetUp(out var party, out var seatCount)
            ? SavedPartyListing.Plan(saved, coming, party.Members, seatCount, guests)
            : new SavedPartyListingPlan([], [], [], [], SavedPartyPlacement.None(0), ["Open Recruitment Criteria for your party first, as its leader."]);

    public unsafe SavedPartyWrite Write(SavedParty saved, IEnumerable<int>? coming, IEnumerable<int> guests)
    {
        if (!this.CanSetUp(out var party, out var seatCount))
        {
            return new SavedPartyWrite("Open Recruitment Criteria for your party first, as its leader.", [], []);
        }

        var plan = SavedPartyListing.Plan(saved, coming, party.Members, seatCount, guests);
        if (!plan.CanWrite)
        {
            return new SavedPartyWrite(string.Join(" ", plan.Problems), [], []);
        }

        var agent = AgentLookingForGroup.Instance();
        var info = &agent->StoredRecruitmentInfo;
        var partyIds = party.ContentIds.Where(id => id != 0).ToHashSet();
        var occupied = Enumerable.Range(0, seatCount).Select(i => info->MemberContentIds[i] != 0 && (partyIds.Count == 0 || partyIds.Contains(info->MemberContentIds[i]))).ToList();
        var seats = SeatLayoutPlanner.Plan(plan.Slots, seatCount, occupied, party.Members.Count);
        if (!seats.IsValid)
        {
            return new SavedPartyWrite(string.Join(" ", seats.Errors), [], seats.Warnings);
        }

        PartyFinderApplier.WriteMasks(info, seats);
        if (config.RefreshCriteriaWindowAfterWrite)
        {
            agent->PopulateRecruitmentCriteriaPopup(GameUi.IsRecruiting(), PartyFinderUi.PopulateSecondArgument);
            if (!PartyFinderApplier.MasksMatch(info, seats))
            {
                PartyFinderApplier.WriteMasks(info, seats);
            }
        }

        return new SavedPartyWrite(null, seats.Seats, seats.Warnings);
    }
}
