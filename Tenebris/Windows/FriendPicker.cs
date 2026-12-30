using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Tenebris.Core.Drafting;
using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;
using Tenebris.Game;
using Tenebris.Services;

namespace Tenebris.Windows;

/// <summary>
/// The player's friends to click one a slot is held for: their saved parties' members, their friend list on pfsear.ch
/// and, when they want them, the friends only in the game. Picking one only fills in the form; nothing about them is
/// sent before the player holds the slot. Framework (draw) thread.
/// </summary>
internal sealed class FriendPicker(Configuration config, Action saveConfig, TenebrisSession session, ListImportSession lists, FriendListReader friendList, JobIconRenderer icons)
{
    private const int RowsShown = 8;
    private const float GroupsWidth = 140;

    private static float RowHeight => ImGui.GetFrameHeight();

    private static readonly TimeSpan ReadEvery = TimeSpan.FromSeconds(1);

    // How long the lists are good for when the form opens again.
    private static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(1);

    private IReadOnlyList<HoldFriend> friends = [];
    private GameCharacterList game = GameCharacterList.LoggedOut;
    private DateTimeOffset readAt;
    private (int Revision, IReadOnlyList<SavedParty>? Parties) shown;
    private string search = "";
    private bool scrollToPicked;

    /// <summary>Call as the form opens: loads the friends and the jobs they play.</summary>
    public void Open()
    {
        lists.Load(unlessWithin: FreshFor);
        session.LoadParties();
        this.search = "";
        this.readAt = default;
        this.scrollToPicked = true;
    }

    /// <summary>The search field, which takes any name too, and the friends below it.</summary>
    /// <param name="spotOf">Where a friend is in the recruitment already, other than in the slot being held or changed.</param>
    public void Draw(HoldDraft draft, Func<HoldFriend, FriendSpot?> spotOf, float width)
    {
        var status = lists.Watch();
        var parties = session.GetSnapshot().Parties;
        this.Refresh(status, draft);
        ImGui.SetNextItemWidth(width);
        ImGui.InputTextWithHint("##friendSearch", "Search friends or groups, or type Name@World", ref this.search, 240);

        // As high as everyone needs, whatever is searched, so the form doesn't jump: a row each, their headings and the last row.
        var all = this.friends.Where(f => config.OfferGameFriends || f.Source != HoldFriendSource.Game).ToList();
        var rows = Math.Clamp(all.Count + all.DistinctBy(f => f.Source).Count() + 1, 4, RowsShown);
        var background = ImRaii.PushColor(ImGuiCol.ChildBg, UiKit.FrameBackground);
        using (ImRaii.PushStyle(ImGuiStyleVar.ChildRounding, 4 * UiKit.Scale))
        using (var child = ImRaii.Child("##friends", new Vector2(width, (rows * RowHeight) + (ImGui.GetStyle().WindowPadding.Y * 2)), false, ImGuiWindowFlags.AlwaysUseWindowPadding))
        {
            background.Dispose();
            if (child.Success)
            {
                this.DrawList(draft, spotOf, loading: status.Lists == null || parties.Parties == null);
            }
        }

        if (status.LoadError != null)
        {
            DrawError("friends", status.LoadError, () => lists.Load());
        }

        if (parties.Error != null)
        {
            DrawError("saved parties", parties.Error, session.LoadParties);
        }
    }

    private static void DrawError(string what, string error, Action retry)
    {
        UiText.Error($"Couldn't load your {what}: {error}");
        if (ImGui.SmallButton($"Try again##{what}"))
        {
            retry();
        }
    }

    private void Refresh(ListImportStatus status, HoldDraft draft)
    {
        var due = DateTimeOffset.UtcNow >= this.readAt;
        var now = (status.Revision, session.GetSnapshot().Parties.Parties);
        if (!due && this.shown == now)
        {
            return;
        }

        if (due)
        {
            this.game = friendList.Read();
            this.readAt = DateTimeOffset.UtcNow + ReadEvery;
        }

        this.shown = now;
        this.friends = HoldFriends.Of(status.Lists ?? new CharacterLists(), this.game.Characters, now.Parties ?? []);
        draft.Update(this.friends);
    }

    private void DrawList(HoldDraft draft, Func<HoldFriend, FriendSpot?> spotOf, bool loading)
    {
        var found = HoldFriends.Matching(this.friends, this.search);
        var offered = found.Where(f => config.OfferGameFriends || f.Source != HoldFriendSource.Game)
            .ToLookup(f => spotOf(f) is { Movable: false });
        var typed = this.search.Trim();
        if (typed.Length > 0)
        {
            this.DrawTyped(draft, typed);
        }

        if (loading)
        {
            ImGui.TextDisabled("Loading your friends…");
        }
        else if (found.Count == 0 || (offered.Count == 0 && typed.Length == 0))
        {
            UiText.Wrapped(UiKit.Grey, typed.Length > 0 ? "None of your friends match." : "Nobody is in your saved parties or on your friend list on pfsear.ch yet.");
        }

        using (var table = ImRaii.Table("##rows", 3, ImGuiTableFlags.SizingStretchProp))
        {
            if (table.Success)
            {
                ImGui.TableSetupColumn("##name", ImGuiTableColumnFlags.WidthStretch, 1.6f);
                ImGui.TableSetupColumn("##world", ImGuiTableColumnFlags.WidthStretch, 1);
                ImGui.TableSetupColumn("##jobs", ImGuiTableColumnFlags.WidthFixed);
                foreach (var group in offered[false].GroupBy(f => f.Source))
                {
                    this.DrawHeading(group.Key);

                    // The saved parties' members who play the slot's jobs before those who don't.
                    foreach (var friend in group.OrderBy(f => f.Jobs.Count > 0 && draft.JobsFor(f).Count == 0))
                    {
                        this.DrawFriend(friend, draft, spotOf(friend));
                    }
                }

                if (offered[true].Any())
                {
                    DrawHeadingRow("In this recruitment already");
                }

                foreach (var friend in offered[true])
                {
                    this.DrawFriend(friend, draft, spotOf(friend));
                }
            }
        }

        this.scrollToPicked &= loading;
        this.DrawMore(found.Count(f => f.Source == HoldFriendSource.Game));
    }

    /// <summary>Taking what's typed as the name, for someone who isn't a friend.</summary>
    private void DrawTyped(HoldDraft draft, string typed)
    {
        var (name, world) = HoldDraft.Parse(typed);
        if (name.Length == 0 || this.friends.Any(f => f.World != null && world.Length > 0 && f.Is(name, world)))
        {
            return;
        }

        if (ImGui.Selectable($"Hold it for \"{name}\"{(world.Length > 0 ? $" of {world}" : "")}###typed", false, ImGuiSelectableFlags.DontClosePopups))
        {
            draft.Type(typed);
            this.search = "";
        }

        UiKit.Tooltip("For someone who isn't on the list.");
    }

    private void DrawHeading(HoldFriendSource source)
    {
        DrawHeadingRow(source switch
        {
            HoldFriendSource.Party => "Saved parties",
            HoldFriendSource.Listed => "pfsear.ch friends",
            _ => "Only in the game",
        });
        if (source != HoldFriendSource.Game)
        {
            return;
        }

        ImGui.TableSetColumnIndex(2);
        if (ImGui.SmallButton("Hide"))
        {
            this.OfferGameFriends(false);
        }
    }

    private static void DrawHeadingRow(string text)
    {
        ImGui.TableNextRow(ImGuiTableRowFlags.None, RowHeight);
        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled(text);
    }

    private void DrawFriend(HoldFriend friend, HoldDraft draft, FriendSpot? spot)
    {
        using var id = ImRaii.PushId($"{friend.Name}@{friend.World}");
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        var picked = draft.IsFor(friend);
        var taken = spot is { Movable: false };
        using (ImRaii.PushStyle(ImGuiStyleVar.SelectableTextAlign, new Vector2(0, 0.5f)))
        using (ImRaii.Disabled(taken))
        {
            const ImGuiSelectableFlags flags = ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.DontClosePopups | ImGuiSelectableFlags.AllowItemOverlap;
            if (ImGui.Selectable(friend.Name, picked, flags, new Vector2(0, RowHeight - (ImGui.GetStyle().CellPadding.Y * 2))))
            {
                draft.Pick(friend);
            }
        }

        if (picked && this.scrollToPicked)
        {
            ImGui.SetScrollHereY();
        }

        var tooltip = taken ? $"{friend.Name} has {spot!.Slot} already."
            : spot != null ? $"{friend.Name} has {spot.Slot} now: picking them moves them here."
            : friend.Jobs.Count > 0 ? $"In {string.Join(", ", friend.Parties)}, on {string.Join(", then ", friend.Jobs)}."
            : null;
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            FriendNotes.Tooltip(tooltip, friend.Groups, friend.Note);
        }

        ImGui.TableNextColumn();
        ImGui.TextDisabled(friend.World ?? "world unknown");
        ImGui.TableNextColumn();
        if (taken)
        {
            ImGui.TextDisabled(spot!.Label ?? "has a slot");
        }
        else if (draft.JobsFor(friend) is { Count: > 0 } jobs)
        {
            icons.DrawJobs(jobs, 18);
        }
        else if (friend.Groups.Count > 0)
        {
            FriendNotes.Text(UiKit.Violet, FriendNotes.Fit(string.Join(", ", friend.Groups), GroupsWidth * UiKit.Scale, out _));
        }
    }

    /// <summary>The list's last row, for the friends who are only in the game: showing them, or opening the Friend List while the game hasn't loaded it.</summary>
    private void DrawMore(int matching)
    {
        if (this.game.ContentId == 0)
        {
            return;
        }

        if (this.game.Characters.Count > 0)
        {
            if (!config.OfferGameFriends && matching > 0 && DrawLink($"Show {matching} more from the game's friend list"))
            {
                this.OfferGameFriends(true);
            }

            return;
        }

        var available = SocialWindows.CanOpen(CharacterList.Friends);
        using (ImRaii.Disabled(!available))
        {
            if (DrawLink("Open the game's Friend List for more"))
            {
                this.OfferGameFriends(true);
                SocialWindows.Open(CharacterList.Friends);
            }
        }

        UiKit.Tooltip(available ? "The game hasn't loaded your friends yet, or you have none there. Once it's open they show up here." : "The game doesn't let you open it right now.");
    }

    private static bool DrawLink(string text)
    {
        using var color = ImRaii.PushColor(ImGuiCol.Text, UiKit.Violet);
        return ImGui.Selectable(text, false, ImGuiSelectableFlags.DontClosePopups);
    }

    private void OfferGameFriends(bool offer)
    {
        config.OfferGameFriends = offer;
        saveConfig();
    }
}
