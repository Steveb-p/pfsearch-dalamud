using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using PfSearch.Core.Model;

namespace PfSearch.Game;

/// <param name="ContentId">The logged-in character, or 0 when logged out.</param>
/// <param name="Unnamed">How many of them the game has no name or home world for.</param>
internal sealed record GameCharacterList(ulong ContentId, IReadOnlyList<GameCharacter> Characters, int Unnamed)
{
    public static GameCharacterList LoggedOut { get; } = new(0, [], 0);
}

/// <summary>
/// Reads the logged-in character's friend list as the game has it in memory. Never asks the game server for it
/// (<c>RequestData</c>): the player does, by opening the friend list. Framework thread only.
/// </summary>
/// <remarks>
/// TODO(in-game): check whether the list is there before the player first opens it, whether the friend list's own group
/// filter leaves anyone out of it, and that a friend on another data centre or a deleted one has an empty name or theirs.
/// </remarks>
internal sealed unsafe class FriendListReader(IPlayerState playerState, GameLookups gameData)
{
    public GameCharacterList Read()
    {
        if (!playerState.IsLoaded || playerState.ContentId == 0)
        {
            return GameCharacterList.LoggedOut;
        }

        var proxy = InfoProxyFriendList.Instance();
        if (proxy == null || proxy->CharData == null)
        {
            return new GameCharacterList(playerState.ContentId, [], 0);
        }

        var entries = proxy->CharDataSpan;
        var count = (int)Math.Min((uint)entries.Length, proxy->GetEntryCount());
        var friends = new List<GameCharacter>(count);
        var unnamed = 0;
        for (var i = 0; i < count; i++)
        {
            ref readonly var entry = ref entries[i];
            if (entry.ContentId == 0 || entry.WaitingForFriendListApproval)
            {
                continue;
            }

            var name = entry.NameString.Trim();
            var world = gameData.WorldName(entry.HomeWorld);
            if (name.Length == 0 || world.Length == 0)
            {
                unnamed++;
                continue;
            }

            friends.Add(new GameCharacter(name, world));
        }

        return new GameCharacterList(playerState.ContentId, friends, unnamed);
    }
}
