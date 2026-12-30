using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Plugin.Services;
using Tenebris.Core.Importing;
using Tenebris.Game;
using Tenebris.Services;

namespace Tenebris.Windows;

/// <summary>
/// Marks the friends on the token owner's friend list on pfsear.ch in the game's Friend List: a badge beside the row,
/// with their groups and the note on them in its tooltip, and another for those being added or removed, or who couldn't be added, from its right-click menu.
/// Drawn over the game and under the plugins' windows; the game's own nodes are left alone, and the badge takes no clicks.
/// </summary>
internal sealed class FriendListMarker(Configuration config, ListImportSession import, FriendListMenu menu, FriendListRows rows, IPluginLog log)
{
    private const float Radius = 8;

    // How long the lists are good for when the Friend List opens again.
    private static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(1);

    private bool wasOpen;
    private bool failed;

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
            if (!ImGui.GetIO().WantCaptureMouse && Vector2.Distance(ImGui.GetMousePos(), center) <= radius)
            {
                FriendNotes.Tooltip(tooltip, listed == null ? [] : status.Lists!.GroupNamesOf(listed), listed?.Note);
            }
        }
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
