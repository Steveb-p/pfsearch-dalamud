using System.Collections.Generic;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using Tenebris.Core.Jobs;
using Tenebris.Core.Reconciliation;

namespace Tenebris.Game;

/// <summary>Read-only dumps of Party Finder state for the Debug section. Framework thread only.</summary>
internal static unsafe class RecruitmentInspector
{
    /// <summary>
    /// The agent's stored recruitment (what the Recruitment Criteria window edits and submits). Set up a listing by
    /// hand with omitted slots, then dump, to see how the game encodes them.
    /// </summary>
    public static List<string> DumpRecruitment(ICondition condition, IGameGui gameGui)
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

        // The private listing's password: the raw value, what the plugin reads it as, and what the window shows.
        var privacy = PartyFinderUi.DecodePassword(r->Password);
        lines.Add($"Password raw={r->Password} (0x{r->Password:X4}) -> " + (privacy.IsPrivate
            ? $"private, password {privacy.Password}" + (privacy.Password is { } number && ListingPassword.IsTenebrisPassword(number) ? "" : " (set in game, not a pfsear.ch password)")
            : "not private"));
        var window = (AddonLookingForGroupCondition*)GameUi.GetReadyAddon(gameGui, PartyFinderUi.ConditionAddon);
        if (window == null)
        {
            lines.Add("Recruitment Criteria window not open (its Private checkbox and password field aren't dumped).");
        }
        else
        {
            var box = window->FormPrivatePartyCheckbox;
            var input = window->PasswordNumericInput;
            lines.Add($"Window: Private checkbox={(box == null ? "?" : box->IsChecked.ToString())} password field={(input == null ? "?" : input->Value.ToString())}");
        }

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
