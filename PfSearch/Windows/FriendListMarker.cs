using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Services;
using PfSearch.Core.Importing;
using PfSearch.Core.Model;
using PfSearch.Game;
using PfSearch.Services;

namespace PfSearch.Windows;

/// <summary>
/// Marks the friends on the token owner's friend list on pfsear.ch in the game's Friend List: a badge beside the row,
/// with their groups and the note on them in its tooltip, and another for those being added or removed, or who couldn't be added, from its right-click menu.
/// Clicking the badge of someone listed opens their note and groups. Drawn over the game and under the plugins' windows; the game's own nodes are left alone.
/// </summary>
internal sealed class FriendListMarker(Configuration config, ListImportSession import, FriendListMenu menu, FriendListRows rows, FriendNoteWindow noteWindow, IPluginLog log)
{
    private const float Radius = 8;

    // How much larger than the badge the place to click is.
    private const float ClickReach = 1.3f;

    // How long the lists are good for when the Friend List opens again.
    private static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(1);

    private bool wasOpen;
    private bool failed;

    // Whose badge the pointer was on in the last frame, with nothing over it: from then on it's this plugin that has the mouse.
    private GameCharacter? pointedAt;

    public void Draw()
    {
        if (this.failed || !config.MarkListedFriends || !config.GetConnection().IsComplete)
        {
            return;
        }

        try
        {
            var open = rows.IsOpen;
            if (open && !this.wasOpen)
            {
                import.Load(unlessWithin: FreshFor);
            }

            this.wasOpen = open;
            if (open)
            {
                this.DrawBadges();
            }
        }
        catch (Exception e)
        {
            this.failed = true;
            log.Error(e, "Marking the Friend List failed; off until the plugin is reloaded");
        }
    }

    private void DrawBadges()
    {
        var status = import.Watch();
        var wasPointedAt = this.pointedAt;
        this.pointedAt = null;
        foreach (var row in rows.Visible())
        {
            if (menu.MarkOf(row.Friend, status) is not { } mark)
            {
                continue;
            }

            var listed = mark.Kind == FriendMarkKind.Listed ? status.Lists?.Friends.FirstOrDefault(l => l.Is(row.Friend)) : null;
            var (icon, color, tooltip) = mark.Kind switch
            {
                FriendMarkKind.Listed => (string.IsNullOrEmpty(listed?.Note) ? FontAwesomeIcon.Check : FriendNotes.Icon, UiKit.AcceptButton, "On your friend list on pfsear.ch"),
                FriendMarkKind.Waiting => (FontAwesomeIcon.HourglassHalf, UiKit.Muted, "Being added to your friend list on pfsear.ch"),
                FriendMarkKind.Removing => (FontAwesomeIcon.HourglassHalf, UiKit.Muted, "Being taken off your friend list on pfsear.ch"),
                _ => (FontAwesomeIcon.Exclamation, UiKit.DeclineButton, $"Not added to your friend list on pfsear.ch.\n{mark.Problem}"),
            };
            var radius = Radius * row.Scale;
            var center = ImGuiHelpers.MainViewport.Pos + row.Left - new Vector2(radius, 0);
            DrawBadge(center, radius, icon, color);
            if (Vector2.Distance(ImGui.GetMousePos(), center) > radius * ClickReach || (ImGui.GetIO().WantCaptureMouse && wasPointedAt != row.Friend))
            {
                continue;
            }

            if (listed == null)
            {
                FriendNotes.Tooltip(tooltip, [], null);
                continue;
            }

            if (ClickArea(center, radius * ClickReach, out var onTop))
            {
                noteWindow.Show(listed, center + new Vector2(radius * 2, radius));
            }

            if (onTop)
            {
                this.pointedAt = row.Friend;
                FriendNotes.Tooltip(tooltip, status.Lists!.GroupNamesOf(listed), listed.Note, config.ShowFriendBadgeHint ? "Click to change your note and their groups." : null);
            }
        }
    }

    /// <summary>
    /// An invisible window over the badge the pointer is on, so that a click on it doesn't reach the game. Only there meanwhile: the
    /// rest of the row stays the game's.
    /// </summary>
    /// <param name="onTop">Whether the pointer is on it, with no other window over it.</param>
    private static bool ClickArea(Vector2 center, float reach, out bool onTop)
    {
        var size = new Vector2(reach * 2);
        ImGui.SetNextWindowPos(center - (size / 2));
        ImGui.SetNextWindowSize(size);
        using var style = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero).Push(ImGuiStyleVar.WindowMinSize, Vector2.One);
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings
                                       | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoDocking;
        var clicked = false;
        onTop = false;
        if (ImGui.Begin("##TenebrisFriendBadge", flags))
        {
            clicked = ImGui.InvisibleButton("##badge", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight);

            // In its first frame the pointer isn't counted as on it yet, though nothing else has the mouse.
            onTop = ImGui.IsItemHovered() || !ImGui.GetIO().WantCaptureMouse;
            if (onTop)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            }
        }

        ImGui.End();
        return clicked;
    }

    private static void DrawBadge(Vector2 center, float radius, FontAwesomeIcon badge, Vector4 color)
    {
        var drawList = ImGui.GetBackgroundDrawList(ImGuiHelpers.MainViewport);
        drawList.AddCircleFilled(center, radius, ImGui.GetColorU32(color));
        drawList.AddCircle(center, radius, ImGui.GetColorU32(new Vector4(1, 1, 1, 0.75f)), 0, MathF.Max(1, radius / 9));

        var font = UiBuilder.IconFont;
        var icon = badge.ToIconString();
        ImGui.PushFont(font);
        var fontSize = radius * 1.05f;
        var size = ImGui.CalcTextSize(icon) * (fontSize / ImGui.GetFontSize());
        ImGui.PopFont();
        drawList.AddText(font, fontSize, center - (size / 2), ImGui.GetColorU32(Vector4.One), icon);
    }
}
