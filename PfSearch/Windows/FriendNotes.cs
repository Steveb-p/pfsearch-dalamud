using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using PfSearch.Core.Model;
using PfSearch.Services;

namespace PfSearch.Windows;

/// <summary>What the player wrote on pfsear.ch about someone, and the groups they put them in. Private to the player. Draw thread.</summary>
internal sealed class FriendNotes(ListImportSession lists)
{
    public const FontAwesomeIcon Icon = FontAwesomeIcon.FileAlt;

    private const float TooltipWidth = 420;

    // Longer than any row has room for.
    private const int LineLength = 200;

    // How long the lists are good for when someone else registers.
    private static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(1);

    private readonly HashSet<int> seen = [];

    /// <summary>After the name of someone registered: an icon with the player's note on them, and their groups, in its tooltip.</summary>
    public void DrawFor(Registration registration)
    {
        if (this.seen.Add(registration.Id))
        {
            lists.Load(unlessWithin: FreshFor);
        }

        if (lists.Watch().Lists is not { } known
            || known.Find(new GameCharacter(registration.Character.Name, registration.Character.World)) is not { Note: { Length: > 0 } note } listed)
        {
            return;
        }

        ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
        UiKit.Icon(Icon, UiKit.Violet);
        if (ImGui.IsItemHovered())
        {
            Tooltip(null, known.GroupNamesOf(listed), note, "Your note, only you see it.");
        }
    }

    /// <summary>The groups and the note in one dim line, cut to the width left, with all of it in its tooltip. Nothing when there's neither.</summary>
    public static void Line(IReadOnlyList<string> groups, string? note)
    {
        if (groups.Count == 0 && string.IsNullOrEmpty(note))
        {
            return;
        }

        ImGui.BeginGroup();
        var cut = false;
        if (groups.Count > 0)
        {
            var names = Fit(string.Join(", ", groups), ImGui.GetContentRegionAvail().X, out cut);
            Text(UiKit.Violet, names);
        }

        if (!string.IsNullOrEmpty(note) && !cut)
        {
            if (groups.Count > 0)
            {
                ImGui.SameLine(0, 0);
                ImGui.TextDisabled(" · ");
                ImGui.SameLine(0, 0);
            }

            var text = Fit(note.ReplaceLineEndings(" "), ImGui.GetContentRegionAvail().X, out _);
            Text(UiKit.Grey, text);
        }

        ImGui.EndGroup();
        if (ImGui.IsItemHovered())
        {
            Tooltip(null, groups, note);
        }
    }

    /// <summary>A tooltip with the heading, the groups, and the note with its line breaks. Nothing when there's none of them.</summary>
    public static void Tooltip(string? heading, IReadOnlyList<string> groups, string? note, string? footer = null)
    {
        var hasNote = !string.IsNullOrEmpty(note);
        if (heading == null && groups.Count == 0 && !hasNote)
        {
            return;
        }

        using var tooltip = ImRaii.Tooltip();
        ImGui.PushTextWrapPos(TooltipWidth * UiKit.Scale);
        if (heading != null)
        {
            ImGui.TextUnformatted(heading);
        }

        if (groups.Count > 0)
        {
            ImGui.TextUnformatted($"{(groups.Count == 1 ? "Group" : "Groups")}: {string.Join(", ", groups)}");
        }

        if (hasNote)
        {
            if (heading != null || groups.Count > 0)
            {
                ImGui.Spacing();
            }

            ImGui.TextUnformatted(note!);
        }

        if (footer != null)
        {
            ImGui.Spacing();
            ImGui.TextDisabled(footer);
        }

        ImGui.PopTextWrapPos();
    }

    /// <summary>What the player typed, as it is.</summary>
    public static void Text(Vector4 color, string text, bool wrapped = false)
    {
        using var pushed = ImRaii.PushColor(ImGuiCol.Text, color);
        if (wrapped)
        {
            ImGui.PushTextWrapPos(0);
        }

        ImGui.TextUnformatted(text);
        if (wrapped)
        {
            ImGui.PopTextWrapPos();
        }
    }

    /// <summary>As much of the text as the width takes, ending in "…" when that isn't all of it.</summary>
    public static string Fit(string text, float width, out bool cut)
    {
        cut = text.Length > LineLength || ImGui.CalcTextSize(text).X > width;
        if (!cut)
        {
            return text;
        }

        var (fits, tooLong) = (0, Math.Min(text.Length, LineLength) + 1);
        while (tooLong - fits > 1)
        {
            var middle = (fits + tooLong) / 2;
            if (ImGui.CalcTextSize(text[..middle] + "…").X <= width)
            {
                fits = middle;
            }
            else
            {
                tooLong = middle;
            }
        }

        if (fits > 0 && char.IsHighSurrogate(text[fits - 1]))
        {
            fits--;
        }

        return text[..fits].TrimEnd() + "…";
    }
}
