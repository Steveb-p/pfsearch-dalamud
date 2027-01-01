using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility.Raii;
using PfSearch.Core.Api;
using PfSearch.Core.Model;
using PfSearch.Services;

namespace PfSearch.Windows;

/// <summary>
/// Changes the player's private notes and friend groups on pfsear.ch, for <see cref="CharacterListsPanel"/> and <see cref="FriendNoteWindow"/>: the forms, and what's typed in them
/// until pfsear.ch has it. Notes and groups' details go on Save, who's in a group on each click. Draw thread.
/// </summary>
internal sealed class ListEditor(ListImportSession lists)
{
    // How many friends the picker shows before it scrolls.
    private const int FriendsShown = 10;

    private readonly Dictionary<string, NoteDraft> notes = [];

    private PfSearchConnection? connection;
    private GroupDraft? made;
    private GroupDraft? changed;
    private string friendSearch = "";
    private string groupForFriend = "";

    /// <summary>What's typed, kept until it went through: when it didn't, it's there to send again.</summary>
    private abstract class Draft
    {
        public string Note { get; set; } = "";

        /// <summary>Null unless it's on its way.</summary>
        public ListEdit? Sent { get; set; }

        public string? Error { get; set; }

        public bool Focus { get; set; } = true;

        /// <returns>Whether it went through.</returns>
        public bool Finish(ListImportStatus status, ListImportSession lists)
        {
            if (this.Sent == null || status.Pending.Contains(this.Sent))
            {
                return false;
            }

            var failed = status.Failed.FirstOrDefault(f => f.Edit == this.Sent);
            if (failed.Edit == null)
            {
                return true;
            }

            this.Error = $"{failed.Edit.Failure}: {failed.Error}";
            this.Sent = null;
            lists.ForgetFailed(failed.Edit);
            return false;
        }
    }

    private sealed class NoteDraft : Draft;

    private sealed class GroupDraft(FriendGroup? group) : Draft
    {
        public FriendGroup? Group => group;

        public string Name { get; set; } = group?.Name ?? "";
    }

    /// <summary>Closes the forms whose changes went through. Called before anything else is drawn.</summary>
    /// <returns>The group just made with <see cref="NewGroup"/>, to show.</returns>
    public FriendGroup? Update(ListImportStatus status, PfSearchConnection current)
    {
        if (this.connection != current)
        {
            this.connection = current;
            this.notes.Clear();
            this.made = this.changed = null;
        }

        foreach (var id in this.notes.Where(n => n.Value.Finish(status, lists)).Select(n => n.Key).ToList())
        {
            this.notes.Remove(id);
        }

        if (this.changed?.Finish(status, lists) == true)
        {
            this.changed = null;
        }

        if (this.made is not { } draft || !draft.Finish(status, lists))
        {
            return null;
        }

        this.made = null;
        return status.Made is { } last && last.Edit == draft.Sent ? last.Group : null;
    }

    public bool IsWritingNote(ListedCharacter character) => this.notes.ContainsKey(character.LodestoneId);

    /// <summary>Opens the form for the note, or leaves it open with what's typed in it.</summary>
    public void OpenNote(ListedCharacter character)
        => this.notes.TryAdd(character.LodestoneId, new NoteDraft { Note = NoteText.Clean(character.Note) });

    /// <summary>Closes the form and drops what's typed in it, unless that's on its way: should it fail, it's there the next time.</summary>
    public void CloseNote(ListedCharacter character)
    {
        if (this.notes.TryGetValue(character.LodestoneId, out var draft) && draft.Sent == null)
        {
            this.notes.Remove(character.LodestoneId);
        }
    }

    /// <summary>The button that opens the note's form under the character.</summary>
    public void NoteButton(ListedCharacter character)
    {
        var writing = this.IsWritingNote(character);
        using var disabled = ImRaii.Disabled(writing);
        if (UiKit.IconButton("note", FontAwesomeIcon.Pen, $"{(string.IsNullOrEmpty(character.Note) ? "Write a note on" : "Change your note on")} {character.Name}. Only you see it.") && !writing)
        {
            this.OpenNote(character);
        }
    }

    /// <summary>The form for a note, when it's open.</summary>
    /// <param name="width">All that's left when not given.</param>
    public void DrawNote(ListedCharacter character, float? width = null)
    {
        if (!this.notes.TryGetValue(character.LodestoneId, out var draft))
        {
            return;
        }

        var enter = NoteField(draft, width ?? ImGui.GetContentRegionAvail().X, 74);
        DrawError(draft);
        var saving = draft.Sent != null;
        using (ImRaii.Disabled(saving || NoteText.IsTooLong(draft.Note)))
        {
            if ((UiKit.ColoredButton(saving ? "Saving…###save" : "Save (Ctrl+Enter)###save", UiKit.PrimaryButton) || enter) && !saving && !NoteText.IsTooLong(draft.Note))
            {
                var note = NoteText.Clean(draft.Note);
                if (note == NoteText.Clean(character.Note))
                {
                    this.notes.Remove(character.LodestoneId);
                }
                else
                {
                    this.Send(draft, new WriteNote(character, note));
                }
            }
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(saving))
        {
            if (ImGui.Button("Cancel"))
            {
                this.notes.Remove(character.LodestoneId);
            }
        }

        ImGui.SameLine();
        ImGui.TextDisabled(NoteText.Count(draft.Note) ?? (!string.IsNullOrEmpty(character.Note) && NoteText.Clean(draft.Note).Length == 0 ? "Saving it empty removes the note." : "Only you see it."));
    }

    /// <summary>The button that picks the groups a friend is in, in its popup.</summary>
    public void GroupsButton(ListedCharacter friend, ListImportStatus status)
    {
        if (UiKit.IconButton("groups", FontAwesomeIcon.Users, $"Pick the groups {friend.Name} is in."))
        {
            this.groupForFriend = "";
            lists.ForgetFailed();
            ImGui.OpenPopup("##groupsOf");
        }

        using var popup = ImRaii.Popup("##groupsOf");
        if (!popup.Success)
        {
            return;
        }

        ImGui.TextDisabled($"{friend.Name}'s groups");
        this.DrawGroupsOf(friend, status);
    }

    /// <summary>A tick for each group the friend can be in, and a field to make another.</summary>
    public void DrawGroupsOf(ListedCharacter friend, ListImportStatus status)
    {
        var known = status.Lists!;
        foreach (var group in known.Groups)
        {
            var member = ListEdit.WillBeIn(friend, group, status.Pending);
            if (ImGui.Checkbox($"{Label(group)}###in{group.Id}", ref member))
            {
                lists.Edit(new SetMembership(group, friend, member));
            }
        }

        if (known.Groups.Count > 0)
        {
            ImGui.Separator();
        }

        if (known.GroupsFull)
        {
            ImGui.TextDisabled(FullText);
        }
        else
        {
            this.DrawGroupForFriend(friend, status);
        }

        DrawFailed(status);
    }

    private static string FullText => $"You have {CharacterLists.MaxGroups} groups, the most there can be.\nDelete one to make another.";

    private void DrawGroupForFriend(ListedCharacter friend, ListImportStatus status)
    {
        var making = status.Pending.Any(e => e is MakeGroup);
        var problem = NoteText.GroupNameProblem(this.groupForFriend, status.Lists!);
        var ready = !making && problem == null && this.groupForFriend.Trim().Length > 0;
        ImGui.SetNextItemWidth(170 * UiKit.Scale);
        var enter = ImGui.InputTextWithHint("##newgroup", "New group's name", ref this.groupForFriend, 200, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        using (ImRaii.Disabled(!ready))
        {
            if ((UiKit.ColoredButton(making ? "Making it…###make" : "Make it (Enter)###make", UiKit.PrimaryButton) || enter) && ready)
            {
                lists.Edit(new MakeGroup(NoteText.Clean(this.groupForFriend), "", friend));
                this.groupForFriend = "";
            }
        }

        UiKit.Tooltip($"Makes the group and puts {friend.Name} in it.");
        if (problem != null)
        {
            ImGui.TextColored(UiKit.Orange, problem);
        }
    }

    /// <summary>Width of <see cref="NewGroupButton"/>.</summary>
    public static float NewGroupWidth => ImGuiComponents.GetIconButtonWithTextWidth(FontAwesomeIcon.Plus, "New group");

    public void NewGroupButton(CharacterLists known)
    {
        using (ImRaii.Disabled(known.GroupsFull || this.made != null))
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Plus, "New group"))
            {
                this.made = new GroupDraft(null);
            }
        }

        UiKit.Tooltip(known.GroupsFull ? FullText : null);
    }

    /// <summary>The form for a new group, when it's open.</summary>
    public void DrawNewGroup(CharacterLists known)
    {
        if (this.made != null && !this.DrawGroupForm(this.made, known))
        {
            this.made = null;
        }
    }

    public void ChangeGroupButton(FriendGroup group)
    {
        if (UiKit.IconButton("change-group", FontAwesomeIcon.Pen, "Change the group's name and note."))
        {
            this.changed = new GroupDraft(group) { Note = NoteText.Clean(group.Note) };
        }
    }

    public bool IsChanging(FriendGroup group) => this.changed?.Group?.Id == group.Id;

    /// <summary>The form for the group's name and note, when it's open.</summary>
    public void DrawChangeGroup(FriendGroup group, CharacterLists known)
    {
        if (this.IsChanging(group) && !this.DrawGroupForm(this.changed!, known))
        {
            this.changed = null;
        }
    }

    /// <returns>False once there's nothing left to do with it.</returns>
    private bool DrawGroupForm(GroupDraft draft, CharacterLists known)
    {
        var open = true;
        using var id = ImRaii.PushId($"group{draft.Group?.Id}");
        UiKit.Framed(() =>
        {
            var saving = draft.Sent != null;
            var name = draft.Name;
            var enter = false;
            using (ImRaii.Disabled(saving))
            {
                if (draft.Focus)
                {
                    ImGui.SetKeyboardFocusHere();
                    draft.Focus = false;
                }

                ImGui.SetNextItemWidth(260 * UiKit.Scale);
                enter = ImGui.InputTextWithHint("##name", "The group's name", ref name, 200, ImGuiInputTextFlags.EnterReturnsTrue);
                draft.Name = name;
            }

            ImGui.TextDisabled("Note (optional)");
            enter |= NoteField(draft, ImGui.GetContentRegionAvail().X - (8 * UiKit.Scale), 56);
            var problem = NoteText.GroupNameProblem(draft.Name, known, draft.Group);
            if (problem != null && !saving)
            {
                ImGui.TextColored(UiKit.Orange, problem);
            }

            DrawError(draft);
            var empty = draft.Name.Trim().Length == 0;
            var ready = !saving && problem == null && !empty && !NoteText.IsTooLong(draft.Note);
            using (ImRaii.Disabled(!ready))
            {
                if ((UiKit.ColoredButton(saving ? "Saving…###save" : "Save###save", UiKit.PrimaryButton) || enter) && ready)
                {
                    var (cleanName, note) = (NoteText.Clean(draft.Name), NoteText.Clean(draft.Note));
                    if (draft.Group is not { } group)
                    {
                        this.Send(draft, new MakeGroup(cleanName, note));
                    }
                    else if (cleanName == group.Name && note == NoteText.Clean(group.Note))
                    {
                        open = false;
                    }
                    else
                    {
                        this.Send(draft, new ChangeGroup(group, cleanName, note));
                    }
                }
            }

            UiKit.Tooltip(empty ? "Give the group a name first." : null);
            ImGui.SameLine();
            using (ImRaii.Disabled(saving))
            {
                if (ImGui.Button("Cancel"))
                {
                    open = false;
                }
            }

            ImGui.SameLine();
            ImGui.TextDisabled(NoteText.Count(draft.Note) ?? "Only you see your groups and their notes.");
        });
        return open;
    }

    /// <summary>Width of <see cref="AddFriendsButton"/>.</summary>
    public static float AddFriendsWidth => ImGuiComponents.GetIconButtonWithTextWidth(FontAwesomeIcon.UserPlus, "Add friends");

    /// <summary>Picks who's in the group from everyone on the friend list on pfsear.ch, in its popup.</summary>
    /// <param name="showEveryone">Goes to where friends are imported, when there are none.</param>
    public void AddFriendsButton(FriendGroup group, ListImportStatus status, Action showEveryone)
    {
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.UserPlus, "Add friends", UiKit.PrimaryButton))
        {
            this.friendSearch = "";
            lists.ForgetFailed();
            ImGui.OpenPopup("##addFriends");
        }

        using var popup = ImRaii.Popup("##addFriends");
        if (!popup.Success)
        {
            return;
        }

        var known = status.Lists!;
        if (known.Friends.Count == 0)
        {
            ImGui.TextColored(UiKit.Grey, "Nobody is on your friend list on pfsear.ch yet.");
            if (ImGui.Button("Import friends from the game"))
            {
                showEveryone();
                ImGui.CloseCurrentPopup();
            }

            return;
        }

        var width = 330 * UiKit.Scale;
        if (ImGui.IsWindowAppearing())
        {
            ImGui.SetKeyboardFocusHere();
        }

        ImGui.SetNextItemWidth(width);
        ImGui.InputTextWithHint("##search", "Search by name or world", ref this.friendSearch, 60);
        var found = known.FriendsMatching(this.friendSearch);
        var height = ImGui.GetFrameHeightWithSpacing() * Math.Min(FriendsShown, Math.Max(1, known.Friends.Count));
        using (var rows = ImRaii.Child("##friends", new Vector2(width, height)))
        {
            if (rows.Success)
            {
                if (found.Count == 0)
                {
                    ImGui.TextDisabled("Nobody on your friend list matches.");
                }

                foreach (var friend in found)
                {
                    var member = ListEdit.WillBeIn(friend, group, status.Pending);
                    if (ImGui.Checkbox($"{friend.Name}###{friend.LodestoneId}", ref member))
                    {
                        lists.Edit(new SetMembership(group, friend, member));
                    }

                    UiKit.RightAligned($"world{friend.LodestoneId}", () => ImGui.TextDisabled(friend.World ?? "world unknown"));
                }
            }
        }

        DrawFailed(status);
    }

    public void TakeOutButton(FriendGroup group, ListedCharacter friend, ListImportStatus status)
    {
        using var disabled = ImRaii.Disabled(!ListEdit.WillBeIn(friend, group, status.Pending));
        if (UiKit.IconButton("takeout", FontAwesomeIcon.UserMinus, $"Take {friend.Name} out of the group. They stay on your friend list."))
        {
            lists.Edit(new SetMembership(group, friend, false));
        }
    }

    public void DeleteGroupButton(FriendGroup group, ListImportStatus status)
    {
        var deleting = status.Pending.Any(e => e is DeleteGroup d && d.Group.Id == group.Id);
        using (ImRaii.Disabled(deleting))
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.TrashAlt, deleting ? "Deleting…" : "Delete group", UiKit.DeclineButton))
            {
                lists.ForgetFailed();
                ImGui.OpenPopup("##deleteGroup");
            }
        }

        using var popup = ImRaii.Popup("##deleteGroup");
        if (!popup.Success)
        {
            return;
        }

        FriendNotes.Text(UiKit.Orange, $"Delete {group.Name}{(string.IsNullOrEmpty(group.Note) ? "" : " and its note")}?");
        var members = status.Lists!.MembersOf(group).Count;
        if (members > 0)
        {
            ImGui.TextColored(UiKit.Grey, members == 1 ? "Its member stays on your friend list." : $"Its {members} members stay on your friend list.");
        }

        if (UiKit.ColoredButton("Delete it", UiKit.DeclineButton))
        {
            lists.Edit(new DeleteGroup(group));
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            ImGui.CloseCurrentPopup();
        }
    }

    /// <summary>Why the changes made without a form didn't go through. The forms show their own.</summary>
    public static void DrawFailed(ListImportStatus status)
    {
        foreach (var (edit, error) in FailedClicks(status))
        {
            FriendNotes.Text(UiKit.Red, $"{edit.Failure}: {error}", wrapped: true);
        }
    }

    /// <summary>How many lines to leave for <see cref="DrawFailed"/>.</summary>
    public static int FailedLines(ListImportStatus status) => FailedClicks(status).Count() * 2;

    private static IEnumerable<(ListEdit Edit, string Error)> FailedClicks(ListImportStatus status)
        => status.Failed.Where(f => !f.Edit.FromForm).TakeLast(3);

    private void Send(Draft draft, ListEdit edit)
    {
        draft.Error = null;
        if (lists.Edit(edit))
        {
            draft.Sent = edit;
        }
    }

    private static void DrawError(Draft draft)
    {
        if (draft.Error != null)
        {
            FriendNotes.Text(UiKit.Red, draft.Error, wrapped: draft is NoteDraft); // a group's form is framed, which wraps it
        }
    }

    /// <summary>A field for a note. The game's fields don't wrap lines, so one that's too long for it shows whole below.</summary>
    /// <returns>Whether Ctrl+Enter was pressed in it.</returns>
    private static bool NoteField(Draft draft, float width, float height)
    {
        var note = draft.Note;
        bool enter;
        using (ImRaii.Disabled(draft.Sent != null))
        {
            if (draft is NoteDraft && draft.Focus)
            {
                ImGui.SetKeyboardFocusHere();
                draft.Focus = false;
            }

            enter = ImGui.InputTextMultiline("##note", ref note, 8000, new Vector2(width, height * UiKit.Scale), ImGuiInputTextFlags.EnterReturnsTrue);
            draft.Note = note;
        }

        var padding = ImGui.GetStyle().FramePadding;
        if (ImGui.CalcTextSize(note).X > width - (padding.X * 2) - ImGui.GetStyle().ScrollbarSize)
        {
            FriendNotes.Text(UiKit.Grey, note, wrapped: draft is NoteDraft);
        }

        return enter;
    }

    private static string Label(FriendGroup group) => group.Name.Replace("##", "# #");
}
