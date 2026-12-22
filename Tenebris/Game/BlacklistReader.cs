using System;
using System.Collections.Generic;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Arrays;
using Tenebris.Core.Model;

namespace Tenebris.Game;

/// <summary>
/// Reads the logged-in character's blacklist off the game's own Blacklist window while it's open, and remembers it for
/// that character after. The game's notes are never read. Framework or draw thread.
/// </summary>
/// <remarks>
/// The home worlds are only in the window's texts; <c>InfoProxyBlacklist</c> has the names alone.
/// TODO(in-game): check that all entries are there without scrolling, and how a deleted character or an entry without a world appears.
/// </remarks>
internal sealed unsafe class BlacklistReader(IPlayerState playerState)
{
    private GameCharacterList? last;

    /// <summary>Null until the player opened the Blacklist window with this character.</summary>
    public GameCharacterList? Read()
    {
        if (!playerState.IsLoaded || playerState.ContentId == 0)
        {
            this.last = null;
            return null;
        }

        if (this.last?.ContentId != playerState.ContentId)
        {
            this.last = null;
        }

        var agent = AgentBlacklist.Instance();
        if (agent == null || !agent->IsAddonReady())
        {
            return this.last;
        }

        var texts = BlackListStringArray.Instance();
        var numbers = BlackListNumberArray.Instance();
        if (texts == null || numbers == null)
        {
            return this.last;
        }

        var count = Math.Clamp(numbers->BlackListCount, 0, texts->PlayerNames.Length);
        var characters = new List<GameCharacter>(count);
        var unnamed = 0;
        for (var i = 0; i < count; i++)
        {
            var name = Text(texts->PlayerNames[i].AsSpan());
            var world = Text(texts->Homeworlds[i].AsSpan());
            if (name.Length == 0 || world.Length == 0)
            {
                unnamed++;
                continue;
            }

            characters.Add(new GameCharacter(name, world));
        }

        this.last = new GameCharacterList(playerState.ContentId, characters, unnamed);
        return this.last;
    }

    private static string Text(ReadOnlySpan<byte> text) => SeString.Parse(text).TextValue.Trim();
}
