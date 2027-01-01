using System;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using PfSearch.Core.Drafting;

namespace PfSearch.Game;

/// <summary>Duty names, party sizes and comment text from the game's own data, for drafting and syncing.</summary>
internal sealed class GameLookups(IDataManager dataManager)
{
    /// <summary>The listing's duty as pfsear.ch keys it, with its name from the ContentFinderCondition sheet.</summary>
    public ResolvedDuty Duty(byte dutyType, ushort dutyId) => ListingDuty.Resolve(dutyType, dutyId, this.DutyName);

    /// <summary>
    /// The duty's party size (<c>ContentMemberType.MembersPerParty</c>), for a ContentFinderCondition duty; null when
    /// unknown. Positions are only guessed for 8.
    /// </summary>
    public int? PartySize(byte dutyType, ushort dutyId)
    {
        if (dutyType != ListingDuty.DutyTypeContentFinderCondition || dutyId == 0)
        {
            return null;
        }

        var row = dataManager.GetExcelSheet<ContentFinderCondition>().GetRowOrDefault(dutyId);
        var members = row?.ContentMemberType.ValueNullable?.MembersPerParty ?? 0;
        return members > 0 ? members : null;
    }

    /// <summary>
    /// The duty type of a listing's details, which don't carry one (<c>AgentLookingForGroup.Detailed</c> has a duty id
    /// and a category only): roulettes are type 1; the categories that number their own content (deep dungeons, FATEs,
    /// treasure hunts, the Hunt, the Gold Saucer, gathering forays) type 0; the rest name a ContentFinderCondition row.
    /// TODO(in-game): compare with the received listing's DutyType for the same listing.
    /// </summary>
    public static byte DutyTypeOf(AgentLookingForGroup.DutyCategory category)
    {
        if (category.HasFlag(AgentLookingForGroup.DutyCategory.Roulette))
        {
            return ListingDuty.DutyTypeRoulette;
        }

        const AgentLookingForGroup.DutyCategory selfNumbered = AgentLookingForGroup.DutyCategory.DeepDungeons
                                                               | AgentLookingForGroup.DutyCategory.FATEs
                                                               | AgentLookingForGroup.DutyCategory.TreasureHunts
                                                               | AgentLookingForGroup.DutyCategory.TheHunt
                                                               | AgentLookingForGroup.DutyCategory.GoldSaucer
                                                               | AgentLookingForGroup.DutyCategory.GatheringForays;
        return (category & selfNumbered) != 0 ? ListingDuty.DutyTypeOther : ListingDuty.DutyTypeContentFinderCondition;
    }

    /// <summary>Plain text of a SeString comment buffer (null-terminated), so auto-translate payloads don't turn into garbage.</summary>
    public static string Comment(ReadOnlySpan<byte> bytes)
    {
        var length = bytes.IndexOf((byte)0);
        if (length < 0)
        {
            length = bytes.Length;
        }

        return length == 0 ? "" : new ReadOnlySeStringSpan(bytes[..length]).ExtractText();
    }

    public string WorldName(uint worldId)
        => dataManager.GetExcelSheet<World>().GetRowOrDefault(worldId)?.Name.ExtractText() ?? "";

    private string? DutyName(uint rowId)
        => dataManager.GetExcelSheet<ContentFinderCondition>().GetRowOrDefault(rowId)?.Name.ExtractText();
}
