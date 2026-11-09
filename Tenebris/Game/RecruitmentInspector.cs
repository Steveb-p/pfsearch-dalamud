using System.Collections.Generic;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using Tenebris.Core.Jobs;

namespace Tenebris.Game;

/// <summary>Read-only dumps of Party Finder state for the Debug section. Framework thread only.</summary>
internal static unsafe class RecruitmentInspector
{
    /// <summary>
    /// The agent's stored recruitment (what the Recruitment Criteria window edits and submits). Set up a listing by
    /// hand with omitted slots, then dump, to see how the game encodes them.
    /// </summary>
    public static List<string> DumpRecruitment(ICondition condition)
    {
        var lines = new List<string>();
        var agent = AgentLookingForGroup.Instance();
        if (agent == null)
        {
            lines.Add("AgentLookingForGroup not available.");
            return lines;
        }

        var info = InfoModule.Instance();
        lines.Add($"UsingPartyFinder={condition[ConditionFlag.UsingPartyFinder]} " +
                  $"OnlineStatus{PartyFinderUi.RecruitingOnlineStatusId}={(info != null && info->IsOnlineStatusSet(PartyFinderUi.RecruitingOnlineStatusId))} " +
                  $"OwnListingId={agent->OwnListingId} SearchAreaTab={agent->SearchAreaTab} GroupTypeTab={agent->GroupTypeTab}");

        var r = &agent->StoredRecruitmentInfo;
        lines.Add($"Category={r->SelectedCategory} DutyId={r->SelectedDutyId} DutyType(+0x{PartyFinderUi.DutyTypeOffset:X})={*((byte*)r + PartyFinderUi.DutyTypeOffset)} Objective={r->Objective} " +
                  $"Seats={r->NumberOfSlotsInMainParty} Groups={r->NumberOfGroups} OnePerJob={r->OnePlayerPerJob} " +
                  $"LimitToWorld={r->LimitRecruitingToWorld} Password={r->Password}");
        var seats = r->NumberOfSlotsInMainParty is >= 1 and <= 8 ? r->NumberOfSlotsInMainParty : 8;
        for (var i = 0; i < 8; i++)
        {
            var mask = r->SlotFlags[i];
            lines.Add($"  seat {i + 1}{(i < seats ? "" : " (beyond seat count)")}: {PartyFinderSlotMask.ToHex(mask)} " +
                      $"{PartyFinderSlotMask.Describe(mask)} member={r->MemberContentIds[i]:X}" +
                      (PartyFinderSlotMask.IsUiProducible(mask) ? "" : "  <- has bits outside 1-31"));
        }

        lines.Add($"Comment: \"{r->CommentString}\"");
        return lines;
    }

    public static List<string> DumpButtons(IGameGui gameGui)
    {
        var lines = new List<string>();
        foreach (var name in new[] { PartyFinderUi.LookingForGroupAddon, PartyFinderUi.DetailAddon, PartyFinderUi.ConditionAddon, PartyFinderUi.YesNoAddon })
        {
            var addon = GameUi.GetReadyAddon(gameGui, name);
            if (addon == null)
            {
                lines.Add($"{name}: not open");
                continue;
            }

            lines.Add($"{name}:");
            lines.AddRange(GameUi.DescribeButtons(addon));
        }

        return lines;
    }
}
