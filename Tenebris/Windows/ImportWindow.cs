using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Tenebris.Core.Importing;
using Tenebris.Core.Model;
using Tenebris.Game;
using Tenebris.Services;

namespace Tenebris.Windows;

/// <summary>
/// Picks characters on the logged-in character's friend list or blacklist to add to the same list on pfsear.ch, a tab
/// for each, and takes those listed there off again. Nothing is sent before the player's click, and nothing changes in
/// the game.
/// </summary>
internal sealed class ImportWindow : Window
{
    private static readonly TimeSpan ReadEvery = TimeSpan.FromSeconds(1);

    private readonly Configuration config;
    private readonly TenebrisSession session;
    private readonly ListImportSession import;
    private readonly FriendListReader friendList;
    private readonly BlacklistReader blacklist;
    private readonly ListTab friends = new(CharacterList.Friends, "friend list");
    private readonly ListTab blacklisted = new(CharacterList.Blacklist, "blacklist");

    private ulong contentId;
    private DateTimeOffset readAt;
    private (int Revision, Me? Me) shown = (-1, null);

    // A tab to switch to on the next draw.
    private CharacterList? select;

    public ImportWindow(Configuration config, TenebrisSession session, ListImportSession import, FriendListReader friendList, BlacklistReader blacklist)
        : base("Import from the game###TenebrisImport")
    {
        this.config = config;
        this.session = session;
        this.import = import;
        this.friendList = friendList;
        this.blacklist = blacklist;
        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(480, 420),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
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

        public string People(int count) => (list, count) switch
        {
            (CharacterList.Friends, 1) => "1 friend",
            (CharacterList.Friends, _) => $"{count} friends",
            (_, 1) => "1 blacklisted player",
            _ => $"{count} blacklisted players",
        };
    }

    public void Show(CharacterList? list = null)
    {
        this.select = list;
        this.IsOpen = true;
        this.BringToFront();
    }

    public override void OnOpen()
    {
        this.session.EnsureMe();
        this.import.Load();
        this.readAt = default;
    }

    public override void Draw()
    {
        if (!this.config.GetConnection().IsComplete)
        {
            UiText.Wrapped(UiKit.Orange, "Paste your plugin token first (/pfsearch, Settings).");
            return;
        }

        var status = this.import.Watch();
        this.Refresh(status);
        using var tabs = ImRaii.TabBar("##lists");
        if (!tabs.Success)
        {
            return;
        }

        this.DrawTab("Friend list", this.friends, status);
        this.DrawTab("Blacklist", this.blacklisted, status);
        this.select = null;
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

    private void DrawTab(string label, ListTab tab, ListImportStatus status)
    {
        using var item = ImRaii.TabItem(label, this.select == tab.List ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None);
        if (!item.Success)
        {
            return;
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
                     + (status.RemoveError != null ? ImGui.GetTextLineHeightWithSpacing() * 2 : 0);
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
        using var table = ImRaii.Table("##rows", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp);
        if (!table.Success)
        {
            return;
        }

        ImGui.TableSetupColumn("##character", ImGuiTableColumnFlags.WidthStretch, 3);
        ImGui.TableSetupColumn("##world", ImGuiTableColumnFlags.WidthStretch, 1.5f);
        ImGui.TableSetupColumn("##standing", ImGuiTableColumnFlags.WidthStretch, 2);
        ImGui.TableSetupColumn("##remove", ImGuiTableColumnFlags.WidthFixed, UiKit.IconButtonWidth(FontAwesomeIcon.Times));
        foreach (var row in rows)
        {
            using var id = ImRaii.PushId($"{row.Character.Name}@{row.Character.World}");
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            using (ImRaii.Disabled(running || !row.CanTick))
            {
                var on = tab.Checklist.IsTicked(row);
                if (ImGui.Checkbox(row.Character.Name, ref on))
                {
                    tab.Checklist.Tick([row], on);
                }
            }

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled(row.Character.World);
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            var removing = row.Listed != null && row.Listed == status.Removing;
            var (text, color, tooltip) = removing ? ("removing…", UiKit.Grey, null) : Describe(row.Standing, tab.List);
            ImGui.TextColored(color, text);
            UiKit.Tooltip(tooltip);
            ImGui.TableNextColumn();
            if (row.Listed != null && !removing)
            {
                this.DrawRemove(row.Listed, row.Standing == ImportStanding.Blacklisted ? "blacklist" : "friend list", status);
            }
        }
    }

    private void DrawRemove(ListedCharacter character, string from, ListImportStatus status)
    {
        var importing = status.Friends.Running || status.Blacklist.Running;
        using var disabled = ImRaii.Disabled(!status.CanRemove);
        if (UiKit.IconButton("remove", FontAwesomeIcon.Times, importing ? "Wait for the import to finish." : $"Take {character.Name} off your {from} on pfsear.ch. Nothing changes in the game."))
        {
            this.import.Remove(character);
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
