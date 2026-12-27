using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Tenebris.Core.Drafting;

namespace Tenebris.Windows;

/// <summary>
/// Who a slot is held for: the friends to pick from, who's picked, and the jobs they'd play. For a slot of an open
/// recruitment and for a seat to hold in one about to be opened. Framework (draw) thread.
/// </summary>
internal sealed class HoldForm(FriendPicker friendPicker, JobIconRenderer icons)
{
    public const float Width = 340;

    /// <summary>Call as the popup it's in opens.</summary>
    public void Open() => friendPicker.Open();

    /// <param name="spotOf">Where a friend is in the recruitment already, other than in this slot.</param>
    public void Draw(HoldDraft draft, Func<HoldFriend, FriendSpot?> spotOf)
    {
        friendPicker.Draw(draft, spotOf, Width * UiKit.Scale);
        ImGui.Spacing();
        DrawHeldFor(draft);
        this.DrawJobs(draft);
        ImGui.Spacing();
    }

    /// <summary>Who the slot would be held for: a friend, a name typed in (with their world to fill in), or whoever plays the jobs.</summary>
    private static void DrawHeldFor(HoldDraft draft)
    {
        if (draft.Name.Length == 0)
        {
            UiKit.Icon(FontAwesomeIcon.Users, UiKit.Muted);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("Whoever joins on one of these jobs");
            return;
        }

        UiKit.Icon(FontAwesomeIcon.User, UiKit.Yellow);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(draft.Name);
        ImGui.SameLine();
        if (draft.IsTyped)
        {
            var world = draft.World;
            ImGui.SetNextItemWidth(110 * UiKit.Scale);
            if (ImGui.InputTextWithHint("##world", "World?", ref world, 50))
            {
                draft.World = world;
            }

            UiKit.Tooltip("Their home world. With it, they're known when they join.");
        }
        else
        {
            ImGui.TextDisabled(draft.World);
        }

        ImGui.SameLine();
        if (UiKit.IconButton("##clear", FontAwesomeIcon.Times, "Nobody by name: hold it for whoever joins on one of the jobs."))
        {
            draft.Clear();
        }
    }

    private void DrawJobs(HoldDraft draft)
    {
        var column = 0;
        foreach (var job in draft.Accepted)
        {
            if (column++ % 9 != 0)
            {
                ImGui.SameLine(0, 4 * UiKit.Scale);
            }

            var on = draft.IsTicked(job);
            if (icons.Toggle(job, on))
            {
                draft.Tick(job, !on);
            }
        }

        if (draft.Picked is { Jobs.Count: > 0 } friend && draft.JobsFor(friend).Count == 0)
        {
            UiText.Warning($"{friend.Name} plays {string.Join(", ", friend.Jobs)} in your saved parties: this slot takes none of them.");
        }
    }
}
