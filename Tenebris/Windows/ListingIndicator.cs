using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Plugin.Services;
using Tenebris.Core.Browsing;
using Tenebris.Core.Model;
using Tenebris.Game;
using Tenebris.Services;

namespace Tenebris.Windows;

/// <summary>
/// Marks the listings recruiting on pfsear.ch in the game's Party Finder list: a badge on the window's left edge beside
/// the row, with the open spots on hover. Drawn over the game and under the plugins' windows; the game's own nodes are
/// left alone, and the badge takes no clicks.
/// </summary>
internal sealed class ListingIndicator(Configuration config, ListingBrowser browser, JobIconRenderer icons, IGameGui gameGui, IPluginLog log)
{
    private const float Radius = 11;
    private const int MostShown = 3;

    private bool failed;

    public void Draw()
    {
        if (this.failed || !config.MarkRecruitingListings || !config.GetConnection().IsComplete)
        {
            return;
        }

        try
        {
            this.DrawBadges();
        }
        catch (Exception e)
        {
            this.failed = true;
            log.Error(e, "Marking the Party Finder's listings failed; off until the plugin is reloaded");
        }
    }

    private void DrawBadges()
    {
        var now = DateTimeOffset.UtcNow;
        var rows = PartyFinderRows.Marked(gameGui, id => browser.Lookups.Find(id, now), out var windowLeft, out var scale);
        var origin = ImGuiHelpers.MainViewport.Pos;
        var radius = Radius * scale;
        MarkedListing? hovered = null;
        foreach (var row in rows)
        {
            var center = origin + new Vector2(MathF.Max(windowLeft, radius), (row.Min.Y + row.Max.Y) / 2);
            DrawBadge(center, radius, row.Marked.Recruitments.Any(r => r.OpenSpots.Count > 0));
            if (!ImGui.GetIO().WantCaptureMouse && Vector2.Distance(ImGui.GetMousePos(), center) <= radius)
            {
                hovered = row.Marked;
            }
        }

        if (hovered != null)
        {
            this.DrawTooltip(hovered);
        }
    }

    private static void DrawBadge(Vector2 center, float radius, bool open)
    {
        var drawList = ImGui.GetBackgroundDrawList(ImGuiHelpers.MainViewport);
        drawList.AddCircleFilled(center, radius, ImGui.GetColorU32(open ? UiKit.AcceptButton : UiKit.Muted));
        drawList.AddCircle(center, radius, ImGui.GetColorU32(new Vector4(1, 1, 1, 0.75f)), 0, MathF.Max(1, radius / 9));

        var font = UiBuilder.IconFont;
        var icon = (open ? FontAwesomeIcon.UserPlus : FontAwesomeIcon.Users).ToIconString();
        ImGui.PushFont(font);
        var fontSize = radius * 1.05f;
        var size = ImGui.CalcTextSize(icon) * (fontSize / ImGui.GetFontSize());
        ImGui.PopFont();
        drawList.AddText(font, fontSize, center - (size / 2), ImGui.GetColorU32(Vector4.One), icon);
    }

    private void DrawTooltip(MarkedListing marked)
    {
        ImGui.BeginTooltip();
        try
        {
            ImGui.TextColored(UiKit.Violet, "Recruiting on pfsear.ch");
            foreach (var recruitment in marked.Recruitments.Take(MostShown))
            {
                ImGui.Separator();
                this.DrawRecruitment(recruitment);
            }

            if (marked.Recruitments.Count > MostShown)
            {
                ImGui.TextDisabled($"and {marked.Recruitments.Count - MostShown} more");
            }
        }
        finally
        {
            ImGui.EndTooltip();
        }
    }

    private void DrawRecruitment(BrowsedRecruitment recruitment)
    {
        ImGui.TextUnformatted(recruitment.Title);
        ImGui.TextColored(
            recruitment.OpenSpots.Count > 0 ? UiKit.Green : UiKit.Grey,
            recruitment.OpenSpots.Count switch
            {
                0 => $"Full: all {recruitment.Slots} spots taken",
                1 => $"1 of {recruitment.Slots} spots open",
                var open => $"{open} of {recruitment.Slots} spots open",
            });
        var labelled = recruitment.OpenSpots.Any(s => s.Label != null);
        foreach (var spot in recruitment.OpenSpots)
        {
            if (labelled)
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(UiKit.Grey, spot.Label ?? "–");
                ImGui.SameLine(32 * UiKit.Scale);
            }

            icons.DrawJobs(spot.AcceptedJobs);
        }
    }
}
