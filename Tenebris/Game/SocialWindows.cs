using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Tenebris.Core.Model;

namespace Tenebris.Game;

/// <summary>
/// Opens the game's Friend List or Blacklist window on the player's click, with the same main command as the Social menu.
/// Framework or draw thread.
/// </summary>
/// <remarks>TODO(in-game): check that it switches tabs when the Social window is open on another one.</remarks>
internal static unsafe class SocialWindows
{
    // Rows of the MainCommand sheet.
    private const uint FriendListCommand = 13;
    private const uint BlacklistCommand = 14;

    public static bool CanOpen(CharacterList list)
    {
        var ui = UIModule.Instance();
        return ui != null && ui->IsMainCommandUnlocked(Command(list));
    }

    public static void Open(CharacterList list)
    {
        var ui = UIModule.Instance();
        if (ui == null)
        {
            return;
        }

        // The command would close a window that's open already.
        var agent = Agent(list);
        if (agent != null && agent->IsAddonReady())
        {
            agent->FocusAddon();
            return;
        }

        ui->ExecuteMainCommand(Command(list));
    }

    private static uint Command(CharacterList list) => list == CharacterList.Friends ? FriendListCommand : BlacklistCommand;

    private static AgentInterface* Agent(CharacterList list) => list == CharacterList.Friends
        ? (AgentInterface*)AgentFriendlist.Instance()
        : (AgentInterface*)AgentBlacklist.Instance();
}
