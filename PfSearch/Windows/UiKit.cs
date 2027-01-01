using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Utility;

namespace PfSearch.Windows;

/// <summary>The small widgets the windows share: chips, status dots, section headings, framed boxes and coloured buttons.</summary>
internal static class UiKit
{
    public static readonly Vector4 Green = ImGuiColors.HealerGreen;
    public static readonly Vector4 Orange = ImGuiColors.DalamudOrange;
    public static readonly Vector4 Yellow = ImGuiColors.DalamudYellow;
    public static readonly Vector4 Red = ImGuiColors.DalamudRed;
    public static readonly Vector4 Violet = ImGuiColors.DalamudViolet;
    public static readonly Vector4 Grey = ImGuiColors.DalamudGrey;
    public static readonly Vector4 Muted = new(0.42f, 0.42f, 0.42f, 1);

    public static readonly Vector4 PrimaryButton = new(0.165f, 0.357f, 0.549f, 1);
    public static readonly Vector4 AcceptButton = new(0.133f, 0.4f, 0.227f, 1);
    public static readonly Vector4 DeclineButton = new(0.416f, 0.165f, 0.165f, 1);

    public static readonly Vector4 FrameBackground = new(1, 1, 1, 0.035f);
    private static readonly Vector4 FrameBorder = new(1, 1, 1, 0.09f);
    private static readonly Vector4 StripBackground = new(1, 1, 1, 0.05f);

    private static readonly Dictionary<uint, float> MeasuredWidths = [];

    public static float Scale => ImGuiHelpers.GlobalScale;

    /// <summary>A rounded label tinted with its colour, as tall as a button so it lines up with the row.</summary>
    public static void Chip(string text, Vector4 color, string? tooltip = null)
    {
        var padding = new Vector2(7, 1) * Scale;
        var size = ImGui.CalcTextSize(text) + (padding * 2);
        var frame = ImGui.GetFrameHeight();
        var min = ImGui.GetCursorScreenPos() + new Vector2(0, MathF.Max(0, (frame - size.Y) / 2));
        ImGui.Dummy(new Vector2(size.X, MathF.Max(size.Y, frame)));
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(min, min + size, ImGui.GetColorU32(color with { W = 0.16f }), size.Y / 2);
        drawList.AddText(min + padding, ImGui.GetColorU32(color), text);
        Tooltip(tooltip);
    }

    /// <summary>Width of a <see cref="Chip"/>.</summary>
    public static float ChipWidth(string text) => ImGui.CalcTextSize(text).X + (14 * Scale);

    /// <summary>A coloured status dot, as tall as a button so it lines up with the row.</summary>
    public static void Dot(Vector4 color, string? tooltip = null)
    {
        var frame = ImGui.GetFrameHeight();
        var pos = ImGui.GetCursorScreenPos();
        ImGui.Dummy(new Vector2(8 * Scale, frame));
        ImGui.GetWindowDrawList().AddCircleFilled(pos + new Vector2(4 * Scale, frame / 2), 4 * Scale, ImGui.GetColorU32(color));
        Tooltip(tooltip);
    }

    /// <summary>Text as tall as a button, so a row keeps its height when it takes the place of one.</summary>
    public static void RowText(Vector4 color, string text)
    {
        ImGui.Dummy(new Vector2(0, ImGui.GetFrameHeight()));
        ImGui.SameLine(0, 0);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(color, text);
    }

    /// <summary>A FontAwesome icon as text.</summary>
    public static void Icon(FontAwesomeIcon icon, Vector4 color)
    {
        ImGui.PushFont(UiBuilder.IconFont);
        try
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(color, icon.ToIconString());
        }
        finally
        {
            ImGui.PopFont();
        }
    }

    /// <summary>A section's heading: its title, then (after <see cref="SectionEnd"/>) a rule to the right edge.</summary>
    public static void SectionStart(string title)
    {
        ImGui.Spacing();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(title);
    }

    /// <summary>Ends a heading begun with <see cref="SectionStart"/>: the rule, and a dim note at its right end.</summary>
    public static void SectionEnd(string? note = null)
    {
        ImGui.SameLine();
        var pos = ImGui.GetCursorScreenPos();
        var available = ImGui.GetContentRegionAvail().X;
        var noteWidth = note != null ? ImGui.CalcTextSize(note).X + ImGui.GetStyle().ItemSpacing.X : 0;
        var y = pos.Y + (ImGui.GetFrameHeight() / 2);
        var end = pos.X + MathF.Max(0, available - noteWidth);
        ImGui.GetWindowDrawList().AddLine(new Vector2(pos.X, y), new Vector2(end, y), ImGui.GetColorU32(ImGuiCol.Separator));
        if (note == null)
        {
            ImGui.Dummy(new Vector2(available, ImGui.GetFrameHeight()));
            return;
        }

        ImGui.SetCursorScreenPos(new Vector2(end + ImGui.GetStyle().ItemSpacing.X, pos.Y));
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled(note);
    }

    public static void Section(string title, string? note = null)
    {
        SectionStart(title);
        SectionEnd(note);
    }

    /// <summary>Draws <paramref name="body"/> in a softly framed box as wide as the space left. No tables inside: it splits the draw list.</summary>
    /// <param name="tint">A coloured background, without the border, for a banner.</param>
    public static void Framed(Action body, Vector4? tint = null)
    {
        var padding = 8 * Scale;
        var drawList = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        drawList.ChannelsSplit(2);
        drawList.ChannelsSetCurrent(1);
        ImGui.SetCursorScreenPos(start + new Vector2(padding, padding));
        ImGui.BeginGroup();
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width - (padding * 2));
        try
        {
            body();
        }
        finally
        {
            ImGui.PopTextWrapPos();
            ImGui.EndGroup();
        }

        var bottom = ImGui.GetItemRectMax().Y + padding;
        drawList.ChannelsSetCurrent(0);
        var max = new Vector2(start.X + width, bottom);
        drawList.AddRectFilled(start, max, ImGui.GetColorU32(tint is { } t ? t with { W = 0.10f } : FrameBackground), 4 * Scale);
        if (tint == null)
        {
            drawList.AddRect(start, max, ImGui.GetColorU32(FrameBorder), 4 * Scale);
        }
        drawList.ChannelsMerge();
        ImGui.SetCursorScreenPos(new Vector2(start.X, bottom));
        ImGui.Dummy(new Vector2(width, 0));
    }

    /// <summary>A strip with a darker background, one row tall, for the window's connection line.</summary>
    public static ImRaii.ChildDisposable Strip(string id)
    {
        using var color = ImRaii.PushColor(ImGuiCol.ChildBg, StripBackground);
        using var rounding = ImRaii.PushStyle(ImGuiStyleVar.ChildRounding, 4 * Scale);
        using var padding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(8, 4) * Scale);
        var height = ImGui.GetFrameHeight() + (8 * Scale);
        return ImRaii.Child(id, new Vector2(0, height), false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.AlwaysUseWindowPadding);
    }

    /// <summary>A button in its own colour (primary, accept, decline), lighter when hovered.</summary>
    public static bool ColoredButton(string label, Vector4 color, bool small = false, float width = 0)
    {
        using var button = ImRaii.PushColor(ImGuiCol.Button, color)
            .Push(ImGuiCol.ButtonHovered, Lighter(color, 1.25f))
            .Push(ImGuiCol.ButtonActive, Lighter(color, 1.45f));
        return small ? ImGui.SmallButton(label) : ImGui.Button(label, new Vector2(width, 0));
    }

    /// <summary>A button that opens a menu, with a caret after its label: an icon, as the game's font has no ▾.</summary>
    public static bool MenuButton(string label, Vector4? color = null)
    {
        var padding = ImGui.GetStyle().FramePadding;
        var gap = ImGui.GetStyle().ItemInnerSpacing.X;
        var text = ImGui.CalcTextSize(label);
        var caret = FontAwesomeIcon.CaretDown.ToIconString();
        Vector2 caretSize;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            caretSize = ImGui.CalcTextSize(caret);
        }

        var width = text.X + gap + caretSize.X + (padding.X * 2);
        var pressed = color is { } c ? ColoredButton($"##{label}", c, width: width) : ImGui.Button($"##{label}", new Vector2(width, 0));
        var min = ImGui.GetItemRectMin();
        var height = ImGui.GetItemRectSize().Y;
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddText(min + padding, ImGui.GetColorU32(ImGuiCol.Text), label);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            drawList.AddText(min + new Vector2(padding.X + text.X + gap, (height - caretSize.Y) / 2), ImGui.GetColorU32(ImGuiCol.Text), caret);
        }

        return pressed;
    }

    /// <summary>A square icon button, with a tooltip.</summary>
    public static bool IconButton(string id, FontAwesomeIcon icon, string tooltip, Vector4? color = null)
    {
        var clicked = color is { } c
            ? ImGuiComponents.IconButton(id, icon, c, Lighter(c, 1.45f), Lighter(c, 1.25f))
            : ImGuiComponents.IconButton(id, icon);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(tooltip);
        }

        return clicked;
    }

    /// <summary>Width of <see cref="ImGuiComponents.IconButton(string, FontAwesomeIcon)"/>.</summary>
    public static float IconButtonWidth(FontAwesomeIcon icon)
    {
        ImGui.PushFont(UiBuilder.IconFont);
        var width = ImGui.CalcTextSize(icon.ToIconString()).X;
        ImGui.PopFont();
        return width + (ImGui.GetStyle().FramePadding.X * 2);
    }

    public static float ButtonWidth(string label) => ImGui.CalcTextSize(label).X + (ImGui.GetStyle().FramePadding.X * 2);

    /// <summary>A dim hint under an option, indented past a checkbox.</summary>
    public static void Hint(string text)
    {
        using var indent = ImRaii.PushIndent(ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X, false);
        UiText.Wrapped(Grey, text);
    }

    public static void Tooltip(string? text)
    {
        if (text != null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(text);
        }
    }

    /// <summary>
    /// Draws <paramref name="draw"/> on the same line, flush against the right edge. Its width is measured as it's
    /// drawn and used from the next frame on, so an auto-sizing window doesn't grow from a wrong guess.
    /// </summary>
    public static void RightAligned(string id, Action draw)
    {
        var key = ImGui.GetID(id);
        ImGui.SameLine();
        if (MeasuredWidths.TryGetValue(key, out var width))
        {
            var x = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - width;
            ImGui.SetCursorPosX(MathF.Max(ImGui.GetCursorPosX(), x));
        }

        ImGui.BeginGroup();
        try
        {
            draw();
        }
        finally
        {
            ImGui.EndGroup();
        }

        MeasuredWidths[key] = ImGui.GetItemRectSize().X;
    }

    /// <summary>Starts a horizontally centred block of <paramref name="width"/>.</summary>
    public static void Center(float width)
        => ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0, (ImGui.GetContentRegionAvail().X - width) / 2));

    private static Vector4 Lighter(Vector4 color, float factor)
        => new(MathF.Min(1, color.X * factor), MathF.Min(1, color.Y * factor), MathF.Min(1, color.Z * factor), color.W);
}

/// <summary>Small text helpers shared by the windows.</summary>
internal static class UiText
{
    private static (string Url, DateTimeOffset At)? CopiedLink;

    public static void Error(string message) => Wrapped(ImGuiColors.DalamudRed, message);

    /// <summary>A small "pfsear.ch" button that opens a recruitment's page in the browser, with the URL as its tooltip, and one that copies the link.</summary>
    public static void RecruitmentLinkButtons(string url)
    {
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.ExternalLinkAlt, "pfsear.ch"))
        {
            Util.OpenLink(url);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("Opens this recruitment on the pfsear.ch website:\n" + url);
        }

        ImGui.SameLine(0, 4 * UiKit.Scale);
        CopyLinkButton(url);
    }

    /// <summary>An icon button that copies a recruitment's link. Its tooltip says so for a moment once it has.</summary>
    public static void CopyLinkButton(string url)
    {
        using var id = ImRaii.PushId(url);
        var copied = CopiedLink is { } link && link.Url == url && DateTimeOffset.UtcNow - link.At < TimeSpan.FromSeconds(3);
        if (UiKit.IconButton("##copyLink", FontAwesomeIcon.Copy, copied ? "Copied ✓" : "Copies the link to this recruitment:\n" + url))
        {
            ImGui.SetClipboardText(url);
            CopiedLink = (url, DateTimeOffset.UtcNow);
        }
    }

    /// <summary>What becomes of the seat of someone who isn't coming: open to anyone, or kept for a guest. The answer, when one is picked.</summary>
    /// <param name="indented">On a line of its own under their name.</param>
    public static bool? AwaySeat(bool guest, bool indented = true)
    {
        using var indent = ImRaii.PushIndent(ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X, false, indented);
        bool? picked = null;
        if (ImGui.RadioButton("Open to anyone", !guest))
        {
            picked = false;
        }

        ImGui.SameLine();
        if (ImGui.RadioButton("Kept for a guest", guest))
        {
            picked = true;
        }

        UiKit.Tooltip("For someone you bring in their place: the seat stays out of the listing, for whoever plays its jobs.");
        return picked;
    }

    public static void Warning(string message) => Wrapped(ImGuiColors.DalamudYellow, message);

    public static void Wrapped(Vector4 color, string message)
    {
        using (ImRaii.PushColor(ImGuiCol.Text, color))
        {
            ImGui.TextWrapped(message);
        }
    }

    public static string Ago(DateTimeOffset at)
    {
        var ago = DateTimeOffset.UtcNow - at;
        if (ago < TimeSpan.FromMinutes(1))
        {
            return $"{Math.Max(0, (int)ago.TotalSeconds)} s ago";
        }

        if (ago < TimeSpan.FromHours(1))
        {
            return $"{(int)ago.TotalMinutes} min ago";
        }

        return ago < TimeSpan.FromDays(1) ? $"{(int)ago.TotalHours} h ago" : at.ToLocalTime().ToString("d MMM HH:mm");
    }
}
