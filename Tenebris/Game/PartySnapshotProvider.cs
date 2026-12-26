using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using Lumina.Excel.Sheets;
using Tenebris.Core.Drafting;
using Tenebris.Core.Jobs;
using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;

namespace Tenebris.Game;

/// <param name="Members">The party in party-list order (the order the game seats them in), the local player included; just the local player when solo.</param>
/// <param name="ContentIds">Content id of each entry of <paramref name="Members"/>, 0 where unknown.</param>
/// <param name="LeaderIndex">Index in <paramref name="Members"/> of the in-game party leader, or -1 when unknown.</param>
internal sealed record PartySnapshot(
    bool IsLoggedIn,
    IReadOnlyList<PartyMember> Members,
    IReadOnlyList<ulong> ContentIds,
    bool IsLocalPlayerLeader,
    bool IsCrossRealm,
    ulong LocalContentId,
    int LeaderIndex = -1)
{
    public static PartySnapshot LoggedOut { get; } = new(false, [], [], false, false, 0);

    /// <summary>The character logged in, or null when nobody is or the game hasn't said yet.</summary>
    public CharacterName? LocalCharacter
        => this.Members.FirstOrDefault(m => m.IsLocalPlayer) is { Name.Length: > 0, World.Length: > 0 } self ? new CharacterName(self.Name, self.World) : null;

    /// <summary>In a party with someone else (not solo).</summary>
    public bool IsInParty => this.Members.Count > 1;

    /// <summary>The party with content ids, for working out who sits where in the listing.</summary>
    public IReadOnlyList<SeatedMember> ToSeatedMembers()
        => this.Members.Select((m, i) => new SeatedMember(
            m.Name, m.World, m.JobCode, i < this.ContentIds.Count ? this.ContentIds[i] : 0, m.IsLocalPlayer, i == this.LeaderIndex)).ToList();

    /// <summary>The in-game party leader, or null when unknown.</summary>
    public SeatedMember? PartyLeader()
        => this.LeaderIndex >= 0 && this.LeaderIndex < this.Members.Count ? this.ToSeatedMembers()[this.LeaderIndex] : null;
}

/// <summary>
/// Reads the leader's party. Framework thread only.
/// </summary>
/// <remarks>
/// <see cref="IPartyList"/> covers a local party. A cross-world party (what a Data Center Party Finder listing
/// produces) lives in <c>InfoProxyCrossRealm</c> instead, and IPartyList is commonly empty for it outside instances,
/// so that's read first.
/// </remarks>
internal sealed unsafe class PartySnapshotProvider(IPartyList partyList, IPlayerState playerState, IDataManager dataManager)
{
    public PartySnapshot Capture()
    {
        if (!playerState.IsLoaded || playerState.ContentId == 0)
        {
            return PartySnapshot.LoggedOut;
        }

        var localContentId = playerState.ContentId;
        var members = new List<PartyMember>();
        var contentIds = new List<ulong>();

        if (InfoProxyCrossRealm.IsCrossRealmParty())
        {
            var proxy = InfoProxyCrossRealm.Instance();
            if (proxy != null && proxy->GroupCount > 0)
            {
                var groupIndex = proxy->LocalPlayerGroupIndex < proxy->GroupCount ? proxy->LocalPlayerGroupIndex : 0;
                var group = proxy->CrossRealmGroups[groupIndex];
                var crossLeader = -1;
                for (var i = 0; i < group.GroupMemberCount; i++)
                {
                    var m = group.GroupMembers[i];
                    if (m.IsPartyLeader)
                    {
                        crossLeader = members.Count;
                    }

                    members.Add(new PartyMember(
                        m.NameString,
                        this.WorldName((uint)m.HomeWorld),
                        JobCatalog.CodeForClassJobId(m.ClassJobId),
                        m.ContentId == localContentId));
                    contentIds.Add(m.ContentId);
                }

                if (members.Count > 0)
                {
                    return new PartySnapshot(true, members, contentIds, InfoProxyCrossRealm.IsLocalPlayerPartyLeader(), true, localContentId, crossLeader);
                }
            }
        }

        if (partyList.Length > 0)
        {
            var leaderContentId = 0UL;
            var leaderIndex = -1;
            for (var i = 0; i < partyList.Length; i++)
            {
                var m = partyList[i];
                if (m == null)
                {
                    continue;
                }

                members.Add(new PartyMember(
                    m.Name.TextValue,
                    m.World.ValueNullable?.Name.ExtractText() ?? "",
                    JobCatalog.CodeForClassJobId(m.ClassJob.RowId),
                    m.ContentId == localContentId));
                contentIds.Add(m.ContentId);
                if (i == partyList.PartyLeaderIndex)
                {
                    leaderContentId = m.ContentId;
                    leaderIndex = members.Count - 1;
                }
            }

            return new PartySnapshot(true, members, contentIds, leaderContentId == localContentId, false, localContentId, leaderIndex);
        }

        members.Add(new PartyMember(
            playerState.CharacterName,
            playerState.HomeWorld.ValueNullable?.Name.ExtractText() ?? "",
            JobCatalog.CodeForClassJobId(playerState.ClassJob.RowId),
            true));
        contentIds.Add(localContentId);
        return new PartySnapshot(true, members, contentIds, true, false, localContentId, 0);
    }

    private string WorldName(uint worldId)
        => dataManager.GetExcelSheet<World>().GetRowOrDefault(worldId)?.Name.ExtractText() ?? $"world {worldId}";
}
