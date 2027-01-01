using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using PfSearch.Core.Importing;
using PfSearch.Core.Model;
using PfSearch.Game;
using PfSearch.Services;

namespace PfSearch.Windows;

/// <summary>
/// Picks characters on the logged-in character's friend list or blacklist to add to the same list on pfsear.ch, and
/// takes those listed there off again. Also shows and changes the player's groups there and their notes. Nothing is sent before the player's click, and nothing changes in the game.
/// </summary>
internal sealed class CharacterListsPanel
{
    private static readonly TimeSpan ReadEvery = TimeSpan.FromSeconds(1);

    // Where the world and the standing start in a row, of its width.
    private const float WorldAt = 0.42f;
    private const float StandingAt = 0.63f;

    // How many rows of groups show before they scroll.
    private const int GroupRowsShown = 3;

    private readonly Configuration config;
    private readonly PfSearchSession session;
    private readonly ListImportSession import;
    private readonly FriendListReader friendList;
    private readonly BlacklistReader blacklist;
    private readonly ListEditor editor;
    private readonly ListTab friends = new(CharacterList.Friends, "friend list");
    private readonly ListTab blacklisted = new(CharacterList.Blacklist, "blacklist");

    private ulong contentId;
    private DateTimeOffset readAt;
    private (int Revision, Me? Me) shown = (-1, null);

    public CharacterListsPanel(Configuration config, PfSearchSession session, ListImportSession import, FriendListReader friendList, BlacklistReader blacklist)
    {
        this.config = config;
        this.session = session;
        this.import = import;
        this.friendList = friendList;
        this.blacklist = blacklist;
        this.editor = new ListEditor(import);
    }

    /// <summary>What the player picks for one of the lists.</summary>
    private sealed class ListTab(CharacterList list, string name)
    {
        public CharacterList List => list;

        /// <summary>"friend list" or "blacklist".</summary>
        public string Name => name;

        public string OpenLabel => list == CharacterList.Friends ? "Open Friend List" : "Open Blacklist";

        public ImportChecklist Checklist { get; } = new(list);

        /// <summary>Null while the game hasn't shown it.</summary>
        public GameCharacterList? Game { get; set; }

        public string Search { get; set; } = "";

        public bool HideListed { get; set; }

        /// <summary>The ID of the group whose members show instead of the game's list.</summary>
        public int? Group { get; set; }

        public string People(int count) => (list, count) switch
        {
            (CharacterList.Friends, 1) => "1 friend",
            (CharacterList.Friends, _) => $"{count} friends",
            (_, 1) => "1 blacklisted player",
            _ => $"{count} blacklisted players",
        };
    }

    /// <summary>Loads the lists from pfsear.ch, and reads the game's again.</summary>
    public void Load()
    {
        this.session.EnsureMe();
        this.import.Load();
        this.readAt = default;
    }

    public void Draw(CharacterList list)
    {
        using var id = ImRaii.PushId(list.ToString());
        var status = this.import.Watch();
        this.Refresh(status);
        if (this.editor.Update(status, this.config.GetConnection()) is { } made)
        {
            this.friends.Group = made.Id;
            this.friends.Search = "";
        }

        this.DrawList(list == CharacterList.Friends ? this.friends : this.blacklisted, status);
    }

    private void Refresh(ListImportStatus status)
    {
        var due = DateTimeOffset.UtcNow >= this.readAt;
        var me = this.session.GetSnapshot().Me;
        if (!due && this.shown == (status.Revision, me))
        {
            return;
        }

        if (due)
        {
            var read = this.friendList.Read();
            if (read.ContentId != this.contentId)
            {
                this.contentId = read.ContentId;
                this.friends.Checklist.Clear();
                this.blacklisted.Checklist.Clear();
            }

            this.friends.Game = read;
            this.blacklisted.Game = this.blacklist.Read();
            this.readAt = DateTimeOffset.UtcNow + ReadEvery;
        }

        this.shown = (status.Revision, me);
        var own = me?.Characters.Select(c => new GameCharacter(c.Name, c.World)).ToList() ?? [];
        foreach (var tab in new[] { this.friends, this.blacklisted })
        {
            tab.Checklist.Update(tab.Game?.Characters ?? [], status.Lists ?? new CharacterLists(), own, status.Of(tab.List).Import);
        }
    }

    private void DrawList(ListTab tab, ListImportStatus status)
    {
        if (tab.List == CharacterList.Friends && status.Lists is { } lists)
        {
            this.DrawGroupButtons(tab, lists);
            this.editor.DrawNewGroup(lists);
            if (lists.Groups.FirstOrDefault(g => g.Id == tab.Group) is { } group)
            {
                this.DrawGroup(tab, group, lists, status);
                return;
            }
        }

        UiText.Wrapped(UiKit.Grey, $"Tick who to add to your {tab.Name} on pfsear.ch. Only the names and home worlds of those you tick are sent, when you press Import. Nothing changes in the game.");
        if (status.Lists == null)
        {
            if (status.LoadError != null)
            {
                this.DrawLoadError(status.LoadError);
            }
            else
            {
                ImGui.TextDisabled("Loading your lists from pfsear.ch…");
            }

            return;
        }

        if (status.LoadError != null)
        {
            this.DrawLoadError(status.LoadError);
        }

        DrawImport(tab, status.Of(tab.List));
        if (this.contentId == 0)
        {
            ImGui.TextDisabled($"Log in to a character to see their {tab.Name}.");
            return;
        }

        if (tab.Checklist.Rows.Count == 0)
        {
            DrawEmpty(tab);
            return;
        }

        this.DrawCharacters(tab, status);
    }

    /// <summary>Everyone, each group with how many are in it, and a button to make another.</summary>
    private void DrawGroupButtons(ListTab tab, CharacterLists lists)
    {
        if (lists.Groups.Count == 0)
        {
            this.editor.NewGroupButton(lists);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("Sort your friends into groups, like your static. Only you see them.");
            return;
        }

        var buttons = lists.Groups.Select(g => (Id: (int?)g.Id, Label: $"{g.Name.Replace("##", "# #")} ({lists.MembersOf(g).Count})")).Prepend((Id: null, Label: "Everyone")).ToList();
        var widths = buttons.Select(b => UiKit.ButtonWidth(b.Label)).Append(ListEditor.NewGroupWidth).ToList();
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var available = ImGui.GetContentRegionAvail().X;
        var rows = Rows(available);
        var scrolls = rows.Max() >= GroupRowsShown;
        if (scrolls)
        {
            rows = Rows(available - ImGui.GetStyle().ScrollbarSize);
        }

        var height = (Math.Min(rows.Max() + 1, GroupRowsShown) * ImGui.GetFrameHeightWithSpacing()) - ImGui.GetStyle().ItemSpacing.Y;
        using var child = ImRaii.Child("##groups", new Vector2(0, height), false, scrolls ? ImGuiWindowFlags.None : ImGuiWindowFlags.NoScrollbar);
        if (!child.Success)
        {
            return;
        }

        var selected = lists.Groups.Any(g => g.Id == tab.Group) ? tab.Group : null;
        for (var i = 0; i < buttons.Count; i++)
        {
            if (i > 0 && rows[i] == rows[i - 1])
            {
                ImGui.SameLine();
            }

            var (id, label) = buttons[i];
            var text = $"{label}###group{id}";
            if (id == selected ? UiKit.ColoredButton(text, UiKit.PrimaryButton) : ImGui.Button(text))
            {
                tab.Group = id;
                tab.Search = "";
            }
        }

        if (rows[^1] == rows[^2])
        {
            ImGui.SameLine();
        }

        this.editor.NewGroupButton(lists);

        // The row each button is on.
        List<int> Rows(float width)
        {
            var result = new List<int>();
            var (row, used) = (0, 0f);
            foreach (var needed in widths)
            {
                if (used > 0 && used + spacing + needed > width)
                {
                    (row, used) = (row + 1, 0);
                }

                used += (used > 0 ? spacing : 0) + needed;
                result.Add(row);
            }

            return result;
        }
    }

    /// <summary>Everyone in the group on pfsear.ch, on the game's friend list or not.</summary>
    private void DrawGroup(ListTab tab, FriendGroup group, CharacterLists lists, ListImportStatus status)
    {
        if (status.LoadError != null)
        {
            this.DrawLoadError(status.LoadError);
        }

        var changing = this.editor.IsChanging(group);
        if (changing)
        {
            this.editor.DrawChangeGroup(group, lists);
        }
        else if (!string.IsNullOrEmpty(group.Note))
        {
            FriendNotes.Text(UiKit.Grey, group.Note, wrapped: true);
        }

        var spacing = ImGui.GetStyle().ItemSpacing.X;
        ImGui.SetNextItemWidth(-(ListEditor.AddFriendsWidth + spacing + (changing ? 0 : UiKit.IconButtonWidth(FontAwesomeIcon.Pen) + spacing)));
        var search = tab.Search;
        if (ImGui.InputTextWithHint("##search", "Search by name or world", ref search, 60))
        {
            tab.Search = search;
        }

        ImGui.SameLine();
        this.editor.AddFriendsButton(group, status, () => tab.Group = null);
        if (!changing)
        {
            ImGui.SameLine();
            this.editor.ChangeGroupButton(group);
        }

        // Never less than a few rows, under a long note.
        var footer = ImGui.GetFrameHeightWithSpacing() + (ListEditor.FailedLines(status) * ImGui.GetTextLineHeightWithSpacing());
        var height = MathF.Max(ImGui.GetFrameHeightWithSpacing() * 4, ImGui.GetContentRegionAvail().Y - footer);
        using (var child = ImRaii.Child("##members", new Vector2(0, height), true))
        {
            if (child.Success)
            {
                this.DrawMembers(tab, group, lists, status);
            }
        }

        ListEditor.DrawFailed(status);
        using (ImRaii.Disabled(status.Loading))
        {
            if (UiKit.IconButton("reload", FontAwesomeIcon.Sync, status.Loading ? "Loading your lists from pfsear.ch…" : "Loads your groups and notes from pfsear.ch again."))
            {
                this.import.Load();
            }
        }

        UiKit.RightAligned("delete-group", () => this.editor.DeleteGroupButton(group, status));
    }

    private void DrawMembers(ListTab tab, FriendGroup group, CharacterLists lists, ListImportStatus status)
    {
        var members = lists.MembersOf(group, tab.Search);
        if (members.Count == 0)
        {
            var searched = tab.Search.Trim().Length > 0 && lists.MembersOf(group).Count > 0;
            FriendNotes.Text(UiKit.Grey, searched ? $"Nobody in {group.Name} matches." : $"Nobody is in {group.Name} yet. Put some of your friends in it with Add friends, above.", wrapped: true);
            if (searched && ImGui.SmallButton("Show all"))
            {
                tab.Search = "";
            }

            return;
        }

        using var table = ImRaii.Table("##rows", 1, ImGuiTableFlags.RowBg);
        if (!table.Success)
        {
            return;
        }

        var buttons = UiKit.IconButtonWidth(FontAwesomeIcon.Pen) + UiKit.IconButtonWidth(FontAwesomeIcon.UserMinus) + ButtonGap;
        foreach (var member in members)
        {
            using var id = ImRaii.PushId(member.LodestoneId);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var left = ImGui.GetCursorPosX();
            var width = ImGui.GetContentRegionAvail().X;
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(member.Name);
            ImGui.SameLine();
            ImGui.SetCursorPosX(left + (width * WorldAt));
            ImGui.TextDisabled(member.World ?? "world unknown");
            ImGui.SameLine();
            ImGui.SetCursorPosX(left + width - buttons);
            this.editor.NoteButton(member);
            ImGui.SameLine(0, ButtonGap);
            this.editor.TakeOutButton(group, member, status);
            this.DrawNote(member, lists.GroupNamesOf(member).Where(g => g != group.Name).ToList());
        }
    }

    private static float ButtonGap => 4 * UiKit.Scale;

    /// <summary>The groups and the note under a name, or the form for the note while it's open.</summary>
    private void DrawNote(ListedCharacter character, IReadOnlyList<string> groups)
    {
        if (this.editor.IsWritingNote(character))
        {
            this.editor.DrawNote(character);
        }
        else
        {
            FriendNotes.Line(groups, character.Note);
        }
    }

    private void DrawLoadError(string error)
    {
        UiText.Error($"Couldn't load your lists from pfsear.ch: {error}");
        if (ImGui.SmallButton("Try again"))
        {
            this.import.Load();
        }
    }

    private static void DrawEmpty(ListTab tab)
    {
        if (tab.List == CharacterList.Friends)
        {
            UiText.Wrapped(UiKit.Yellow, "The game hasn't loaded your friend list yet, or it's empty.");
            UiText.Wrapped(UiKit.Grey, "Open the game's Friend List and your friends show up here. The plugin doesn't ask the game server for them by itself.");
        }
        else if (tab.Game == null)
        {
            UiText.Wrapped(UiKit.Yellow, "Open the game's Blacklist to see it here.");
            UiText.Wrapped(UiKit.Grey, "Keep this window open meanwhile: the plugin reads the names and home worlds off the game's Blacklist window.");
        }
        else
        {
            UiText.Wrapped(UiKit.Yellow, "Your blacklist in the game is empty.");
        }

        DrawUnnamed(tab);
        DrawOpenInGame(tab, UiKit.PrimaryButton);
    }

    private static void DrawOpenInGame(ListTab tab, Vector4? color = null)
    {
        var available = SocialWindows.CanOpen(tab.List);
        using (ImRaii.Disabled(!available))
        {
            if (color is { } c ? UiKit.ColoredButton(tab.OpenLabel, c) : ImGui.Button(tab.OpenLabel))
            {
                SocialWindows.Open(tab.List);
            }
        }

        UiKit.Tooltip(available ? $"Opens your {tab.Name} in the game, which brings this one up to date." : "The game doesn't let you open it right now.");
    }

    private static void DrawUnnamed(ListTab tab)
    {
        if (tab.Game is { Unnamed: > 0 and var unnamed })
        {
            UiText.Wrapped(UiKit.Grey, $"{tab.People(unnamed)} {(unnamed == 1 ? "is" : "are")} left out: the game has no name or home world for them.");
        }
    }

    private static void DrawImport(ListTab tab, ListImportProgress progress)
    {
        if (progress.Import is not { } latest)
        {
            return;
        }

        if (latest.Running)
        {
            UiKit.Framed(() =>
            {
                ImGui.ProgressBar(latest.Total == 0 ? 0 : (float)latest.Done / latest.Total, new Vector2(ImGui.GetContentRegionAvail().X - (8 * UiKit.Scale), 0), $"{latest.Done} of {latest.Total}");
                UiText.Wrapped(UiKit.Grey, "Importing. pfsear.ch looks up the characters it doesn't know on the Lodestone, one every few seconds. You can close this window or the game: it goes on without them.");
                if (progress.ProgressError != null)
                {
                    UiText.Warning($"Couldn't check how far it is: {progress.ProgressError} Trying again shortly.");
                }
            });
            return;
        }

        var unmatched = ImportSummary.Unmatched(latest);
        UiKit.Framed(
            () =>
            {
                ImGui.TextWrapped($"Imported {UiText.Ago(latest.FinishedAt ?? latest.StartedAt)}: {ImportSummary.Of(latest, tab.List)}");
                if (unmatched.Count == 0)
                {
                    return;
                }

                using var tree = ImRaii.TreeNode($"Who couldn't be added ({unmatched.Count})###unmatched");
                if (!tree.Success)
                {
                    return;
                }

                foreach (var entry in unmatched)
                {
                    ImGui.TextUnformatted($"{entry.Name} @ {entry.World}");
                    ImGui.SameLine();
                    ImGui.TextDisabled(entry.Outcome == ImportOutcomes.NotFound ? "the Lodestone has none, or several" : "the Lodestone didn't answer");
                }
            },
            unmatched.Count == 0 ? UiKit.Green : UiKit.Yellow);
    }

    private void DrawCharacters(ListTab tab, ListImportStatus status)
    {
        var progress = status.Of(tab.List);
        ImGui.SetNextItemWidth(MathF.Max(120 * UiKit.Scale, ImGui.GetContentRegionAvail().X - (230 * UiKit.Scale)));
        var search = tab.Search;
        if (ImGui.InputTextWithHint("##search", "Search by name or world", ref search, 60))
        {
            tab.Search = search;
        }

        ImGui.SameLine();
        var hideListed = tab.HideListed;
        if (ImGui.Checkbox("Hide those already listed", ref hideListed))
        {
            tab.HideListed = hideListed;
        }

        UiKit.Tooltip("Leaves out those on your friend list or blacklist on pfsear.ch, and your own characters.");

        var rows = tab.Checklist.Shown(tab.Search, tab.HideListed);
        var footer = (ImGui.GetFrameHeightWithSpacing() * 2) + (tab.Game is { Unnamed: > 0 } ? ImGui.GetTextLineHeightWithSpacing() : 0)
                     + (progress.StartError != null ? ImGui.GetTextLineHeightWithSpacing() * 2 : 0)
                     + (status.RemoveError != null ? ImGui.GetTextLineHeightWithSpacing() * 2 : 0)
                     + (ListEditor.FailedLines(status) * ImGui.GetTextLineHeightWithSpacing());
        using (var child = ImRaii.Child("##characters", new Vector2(0, -footer), true))
        {
            if (child.Success)
            {
                if (rows.Count == 0)
                {
                    DrawNoneShown(tab);
                }
                else
                {
                    this.DrawTable(tab, rows, status);
                }
            }
        }

        if (status.RemoveError != null)
        {
            UiText.Error(status.RemoveError);
        }

        ListEditor.DrawFailed(status);
        this.DrawFooter(tab, rows, progress);
    }

    private static void DrawNoneShown(ListTab tab)
    {
        UiText.Wrapped(UiKit.Grey, tab.Search.Trim().Length > 0
            ? $"None of your {tab.People(tab.Checklist.Rows.Count)} match" + (tab.HideListed ? ", leaving out those already listed." : ".")
            : $"Everyone on your {tab.Name} is listed on pfsear.ch already.");
        if (ImGui.SmallButton("Show all"))
        {
            tab.Search = "";
            tab.HideListed = false;
        }
    }

    private void DrawTable(ListTab tab, IReadOnlyList<ImportRow> rows, ListImportStatus status)
    {
        var running = status.Of(tab.List).Running;
        using var table = ImRaii.Table("##rows", 1, ImGuiTableFlags.RowBg);
        if (!table.Success)
        {
            return;
        }

        foreach (var row in rows)
        {
            using var id = ImRaii.PushId($"{row.Character.Name}@{row.Character.World}");
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var left = ImGui.GetCursorPosX();
            var width = ImGui.GetContentRegionAvail().X;
            using (ImRaii.Disabled(running || !row.CanTick))
            {
                var on = tab.Checklist.IsTicked(row);
                if (ImGui.Checkbox(row.Character.Name, ref on))
                {
                    tab.Checklist.Tick([row], on);
                }
            }

            ImGui.SameLine();
            ImGui.SetCursorPosX(left + (width * WorldAt));
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled(row.Character.World);
            ImGui.SameLine();
            ImGui.SetCursorPosX(left + (width * StandingAt));
            ImGui.AlignTextToFramePadding();
            var removing = row.Listed != null && row.Listed == status.Removing;
            var (text, color, tooltip) = removing ? ("removing…", UiKit.Grey, null) : Describe(row.Standing, tab.List);
            ImGui.TextColored(color, text);
            UiKit.Tooltip(tooltip);
            if (row.Listed == null)
            {
                continue;
            }

            if (!removing)
            {
                var friend = row.Standing == ImportStanding.Friend;
                ImGui.SameLine();
                ImGui.SetCursorPosX(left + width - UiKit.IconButtonWidth(FontAwesomeIcon.Times) - UiKit.IconButtonWidth(FontAwesomeIcon.Pen) - ButtonGap
                                    - (friend ? UiKit.IconButtonWidth(FontAwesomeIcon.Users) + ButtonGap : 0));
                if (friend)
                {
                    this.editor.GroupsButton(row.Listed, status);
                    ImGui.SameLine(0, ButtonGap);
                }

                this.editor.NoteButton(row.Listed);
                ImGui.SameLine(0, ButtonGap);
                this.DrawRemove(row.Listed, row.Standing == ImportStanding.Blacklisted ? "blacklist" : "friend list", status);
            }

            using var indent = ImRaii.PushIndent(ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X, false);
            this.DrawNote(row.Listed, status.Lists!.GroupNamesOf(row.Listed));
        }
    }

    private void DrawRemove(ListedCharacter character, string from, ListImportStatus status)
    {
        var importing = status.Friends.Running || status.Blacklist.Running;
        using var disabled = ImRaii.Disabled(!status.CanRemove);
        if (UiKit.IconButton("remove", FontAwesomeIcon.Times, importing ? "Wait for the import to finish." : $"Take {character.Name} off your {from} on pfsear.ch{(string.IsNullOrEmpty(character.Note) ? "" : ", with your note on them")}. Nothing changes in the game."))
        {
            // Nobody notices a blacklisted character is let back in, so that's asked first.
            if (from == "blacklist")
            {
                ImGui.OpenPopup("##unblacklist");
            }
            else
            {
                this.import.Remove(character);
            }
        }

        using var popup = ImRaii.Popup("##unblacklist");
        if (!popup.Success)
        {
            return;
        }

        ImGui.TextUnformatted($"Take {character.Name} off your blacklist on pfsear.ch?");
        if (UiKit.ColoredButton("Take them off", UiKit.DeclineButton))
        {
            this.import.Remove(character);
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            ImGui.CloseCurrentPopup();
        }
    }

    private void DrawFooter(ListTab tab, IReadOnlyList<ImportRow> rows, ListImportProgress progress)
    {
        var open = rows.Where(r => r.CanTick).ToList();
        using (ImRaii.Disabled(progress.Running || open.Count == 0))
        {
            var on = open.Count > 0 && open.All(tab.Checklist.IsTicked);
            if (ImGui.Checkbox(rows.Count == tab.Checklist.Rows.Count ? $"Select all ({open.Count})###all" : $"Select all shown ({open.Count})###all", ref on))
            {
                tab.Checklist.Tick(open, on);
            }
        }

        UiKit.Tooltip(open.Count == 0 ? "Nobody here is left to import." : null);
        DrawUnnamed(tab);
        if (progress.StartError != null)
        {
            UiText.Error($"Couldn't start the import: {progress.StartError}");
        }

        var ticked = tab.Checklist.Ticked;
        using (ImRaii.Disabled(progress.Running || ticked.Count == 0))
        {
            var label = progress.Starting ? "Starting…" : progress.Running ? "Importing…" : ticked.Count == 0 ? "Import" : $"Import {ticked.Count}";
            if (UiKit.ColoredButton($"{label}###import", UiKit.PrimaryButton))
            {
                this.import.Start(tab.List, ticked);
            }
        }

        UiKit.Tooltip(progress.Running ? "Wait for the import to finish."
            : ticked.Count == 0 ? "Tick someone first."
            : $"Sends the names and home worlds of those ticked to pfsear.ch, which adds them to your {tab.Name} there.");
        var hidden = ticked.Count - rows.Count(tab.Checklist.IsTicked);
        if (hidden > 0 && !progress.Running)
        {
            ImGui.SameLine();
            ImGui.TextDisabled($"{hidden} of them not shown");
        }

        UiKit.RightAligned("open-in-game", () => DrawOpenInGame(tab));
    }

    private static (string Text, Vector4 Color, string? Tooltip) Describe(ImportStanding standing, CharacterList list) => standing switch
    {
        ImportStanding.Friend => ("on your friend list", UiKit.Green, list == CharacterList.Friends
            ? "Already on your friend list on pfsear.ch."
            : "On your friend list on pfsear.ch. Take them off it first to blacklist them."),
        ImportStanding.Blacklisted => ("on your blacklist", UiKit.Red, list == CharacterList.Blacklist
            ? "Already on your blacklist on pfsear.ch."
            : "On your blacklist on pfsear.ch. Take them off it first to add them."),
        ImportStanding.Own => ("your character", UiKit.Grey, "One of your own characters on pfsear.ch."),
        ImportStanding.Waiting => ("waiting…", UiKit.Grey, null),
        ImportStanding.NotFound => ("not found", UiKit.Yellow, "The Lodestone has nobody, or several, by this name and world. They may have been renamed or moved since."),
        ImportStanding.Failed => ("not looked up", UiKit.Yellow, "The Lodestone didn't answer. Import them again later."),
        _ => ("", UiKit.Grey, null),
    };
}
