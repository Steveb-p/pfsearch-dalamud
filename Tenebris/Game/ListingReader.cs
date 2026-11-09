using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using Tenebris.Core.Drafting;
using Tenebris.Core.Reconciliation;

namespace Tenebris.Game;

/// <summary>The leader's live listing, as read out of the game, plus its duty converted for tenebris.</summary>
internal sealed record ListingRead(ListingSnapshot Listing, byte DutyType, ushort DutyId, ResolvedDuty Duty);

/// <summary>
/// Reads the leader's Party Finder listing from <c>AgentLookingForGroup.StoredRecruitmentInfo</c> and the game's own
/// sheets. Local only: memory and game data, nothing sent to the game server or anywhere else. Framework thread only.
/// </summary>
/// <remarks>
/// TODO(in-game): this assumes StoredRecruitmentInfo holds the live listing while recruiting (PfPresets reads it as
/// such, e.g. its slot adjuster). It's also what the Recruitment Criteria window edits, so if it ever turns out to hold
/// something else outside that window, open your listing's Edit window first.
/// </remarks>
internal sealed unsafe class ListingReader(IDataManager dataManager)
{
    public ListingRead? Read(out string error)
    {
        var agent = AgentLookingForGroup.Instance();
        if (agent == null)
        {
            error = "The Party Finder agent isn't available.";
            return null;
        }

        var info = &agent->StoredRecruitmentInfo;
        if (info->NumberOfGroups > 1)
        {
            error = "Your listing is an alliance listing; only normal parties can be turned into a recruitment.";
            return null;
        }

        int seatCount = info->NumberOfSlotsInMainParty;
        if (seatCount is < 1 or > SeatLayoutPlanner.MaxSeats)
        {
            error = $"Your listing reports {seatCount} seats; expected 1-8.";
            return null;
        }

        var seats = new List<ListingSeat>();
        for (var i = 0; i < seatCount; i++)
        {
            seats.Add(new ListingSeat(i, info->SlotFlags[i], info->MemberContentIds[i]));
        }

        var dutyType = *((byte*)info + PartyFinderUi.DutyTypeOffset);
        var dutyId = info->SelectedDutyId;
        var duty = DutyResolver.Resolve(dutyType, dutyId, this.LookupContentFinderCondition);

        error = "";
        return new ListingRead(new ListingSnapshot(seats, ReadComment(info)), dutyType, dutyId, duty);
    }

    private DutyRow? LookupContentFinderCondition(uint rowId)
    {
        var row = dataManager.GetExcelSheet<ContentFinderCondition>().GetRowOrDefault(rowId);
        return row is { } r ? new DutyRow(r.Name.ExtractText(), r.ContentLinkType, r.Content.RowId) : null;
    }

    /// <summary>The comment is SeString bytes, not plain UTF-8: decode it as one so auto-translate payloads don't turn into garbage.</summary>
    private static string ReadComment(AgentLookingForGroup.RecruitmentSub* info)
    {
        var bytes = info->Comment;
        var length = bytes.IndexOf((byte)0);
        if (length < 0)
        {
            length = bytes.Length;
        }

        return length == 0 ? "" : new ReadOnlySeStringSpan(bytes[..length]).ExtractText();
    }
}
