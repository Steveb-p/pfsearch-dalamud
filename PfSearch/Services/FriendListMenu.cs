using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin.Services;
using PfSearch.Core.Api;
using PfSearch.Core.Importing;
using PfSearch.Core.Model;
using PfSearch.Game;

namespace PfSearch.Services;

/// <summary>
/// "Add to pfsear.ch friends" and "Remove from pfsear.ch friends" in the right-click menu of the game's Friend List. Adding
/// sends that friend's name and home world on the click, as an import of one. Nothing changes in the game. Framework thread.
/// </summary>
internal sealed class FriendListMenu : IDisposable
{
    private const string FriendListAddon = "FriendList";

    private const string NotificationTitle = "pfsear.ch friend list";

    private readonly Configuration config;
    private readonly ListImportSession import;
    private readonly NotificationService notifications;
    private readonly IContextMenu contextMenu;
    private readonly GameLookups gameData;
    private readonly IPluginLog log;
    private readonly FriendListEdits edits = new();

    private PfSearchConnection? connection;

    // Who pfsear.ch is being asked to take off the list.
    private GameCharacter? removing;

    public FriendListMenu(Configuration config, ListImportSession import, NotificationService notifications, IContextMenu contextMenu, GameLookups gameData, IPluginLog log)
    {
        this.config = config;
        this.import = import;
        this.notifications = notifications;
        this.contextMenu = contextMenu;
        this.gameData = gameData;
        this.log = log;
        contextMenu.OnMenuOpened += this.OnMenuOpened;
    }

    public void Dispose() => this.contextMenu.OnMenuOpened -= this.OnMenuOpened;

    public FriendMark? MarkOf(GameCharacter friend, ListImportStatus status) => this.edits.MarkOf(friend, status.Lists, status.Friends.Import);

    public void Update()
    {
        if (!this.edits.IsPending)
        {
            return;
        }

        if (this.connection != this.config.GetConnection())
        {
            this.Reset();
            return;
        }

        var status = this.import.Watch();
        if (status.Loading || status.Friends.Starting)
        {
            return;
        }

        this.Tell(this.edits.Settle(status.Friends.Import, status.Friends.StartError, status.Lists));

        if (!this.UpdateRemovals(status) && !status.Friends.Running && this.edits.TakeNext() is { Count: > 0 } next)
        {
            this.log.Information($"Adding {next.Count} from the Friend List's menu to the pfsear.ch friend list");
            this.import.Start(CharacterList.Friends, next);
        }
    }

    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        if (args.AddonName != FriendListAddon || args.Target is not MenuTargetDefault target || !this.config.GetConnection().IsComplete)
        {
            return;
        }

        var friend = new GameCharacter(target.TargetName.Trim(), this.gameData.WorldName(target.TargetHomeWorld.RowId));
        if (friend.Name.Length == 0 || friend.World.Length == 0)
        {
            return;
        }

        var status = this.import.Watch();
        var mark = this.MarkOf(friend, status)?.Kind;
        var blacklisted = status.Lists?.Blacklist.Any(l => l.Is(friend)) == true;
        var (name, edit) = mark switch
        {
            FriendMarkKind.Listed => ("Remove from pfsear.ch friends", this.edits.Remove),
            FriendMarkKind.Waiting => ("Adding to pfsear.ch friends…", null),
            FriendMarkKind.Removing => ("Removing from pfsear.ch friends…", null),
            _ when blacklisted => ("On your pfsear.ch blacklist", null),
            _ => ("Add to pfsear.ch friends", (Action<GameCharacter>?)(f => this.edits.Add(f))),
        };
        args.AddMenuItem(new MenuItem
        {
            Name = name,
            PrefixChar = 'P',
            IsEnabled = edit != null,
            OnClicked = edit == null ? null : _ => this.Edit(friend, edit),
        });
    }

    private void Edit(GameCharacter friend, Action<GameCharacter> edit)
    {
        var current = this.config.GetConnection();
        if (this.connection != current)
        {
            this.Reset();
            this.connection = current;
        }

        edit(friend);
    }

    private void Reset()
    {
        this.edits.Clear();
        this.removing = null;
    }

    private static ListedCharacter? EntryOf(GameCharacter friend, ListImportStatus status) => status.Lists?.Friends.FirstOrDefault(l => l.Is(friend));

    /// <returns>Whether someone is being taken off now.</returns>
    private bool UpdateRemovals(ListImportStatus status)
    {
        if (this.removing is { } asked)
        {
            if (status.Removing != null)
            {
                return true;
            }

            this.removing = null;
            if (status.RemoveError != null)
            {
                this.FinishRemoval(asked, status.RemoveError);
            }
        }

        if (!status.CanRemove || this.edits.NextRemoval is not { } next)
        {
            return false;
        }

        if (EntryOf(next, status) is not { } entry)
        {
            this.FinishRemoval(next, null);
            return false;
        }

        this.removing = next;
        this.import.Remove(entry);
        return true;
    }

    private void FinishRemoval(GameCharacter friend, string? problem)
    {
        this.edits.FinishRemoval(friend);
        this.log.Information($"Removing from the Friend List's menu: {problem ?? "off the pfsear.ch friend list now"}");
        if (problem != null)
        {
            this.notifications.Enqueue(NotificationTitle, problem, NotificationType.Warning);
        }
        else
        {
            this.notifications.Enqueue(NotificationTitle, $"Removed {friend.Name} @ {friend.World}", NotificationType.Success);
        }
    }

    private void Tell(IReadOnlyList<FriendAdded> settled)
    {
        foreach (var (friend, problem) in settled)
        {
            this.log.Information($"Adding from the Friend List's menu: {problem ?? "on the pfsear.ch friend list now"}");
            if (problem != null)
            {
                this.notifications.Enqueue(NotificationTitle, $"Couldn't add {friend.Name}. {problem}", NotificationType.Warning);
            }
        }

        var added = settled.Where(a => a.Problem == null).Select(a => $"{a.Character.Name} @ {a.Character.World}").ToList();
        if (added.Count > 0)
        {
            this.notifications.Enqueue(NotificationTitle, $"Added {string.Join(", ", added)}", NotificationType.Success);
        }
    }
}
