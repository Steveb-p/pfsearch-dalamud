using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using PfSearch.Core.Jobs;

namespace PfSearch.Windows;

/// <summary>
/// Draws job and role icons from the game's own icon files, with the name on hover.
/// </summary>
/// <remarks>
/// Icon ids, checked by extracting them from the game data (2026.10.16) and looking at them:
/// <list type="bullet">
/// <item>job icons: 62100 + ClassJob row id (ui/icon/062000/0621xx; PLD 62119, WHM 62124, SGE 62140, PCT 62142), the
/// same base Dalamud's SamplePlugin uses for the current job;</item>
/// <item>role icons: 62581 tank (blue shield), 62582 healer (green cross), 62583 DPS (red sword); 62584-62587 are the
/// melee / physical ranged / magical ranged variants, not used here.</item>
/// </list>
/// </remarks>
internal sealed class JobIconRenderer(ITextureProvider textures, IDataManager dataManager)
{
    public const uint JobIconBase = 62100;
    public const uint TankIcon = 62581;
    public const uint HealerIcon = 62582;
    public const uint DpsIcon = 62583;

    private readonly Dictionary<uint, string> jobNames = [];

    public static uint RoleIcon(PartyRole role) => role switch
    {
        PartyRole.Tank => TankIcon,
        PartyRole.Healer => HealerIcon,
        _ => DpsIcon,
    };

    /// <summary>The icons for a set of accepted jobs, side by side: role icons for complete roles, job icons for the rest.</summary>
    public void DrawJobs(IEnumerable<string> codes, float size = 20)
    {
        var first = true;
        foreach (var token in JobIconSet.For(codes))
        {
            if (!first)
            {
                ImGui.SameLine(0, 2 * ImGuiHelpers.GlobalScale);
            }

            first = false;
            this.Draw(token, size);
        }

        if (first)
        {
            ImGui.TextDisabled("(none)");
        }
    }

    /// <summary>One job's icon, or its code as text when it isn't a known job.</summary>
    public void DrawJob(string? code, float size = 20)
    {
        if (JobCatalog.TryGetByCode(code, out var job))
        {
            this.Draw(new IconToken(null, job, job.Code), size);
        }
        else
        {
            ImGui.TextUnformatted(code ?? "?");
        }
    }

    /// <summary>A job's icon to click on and off: bright on a green tile while on, dim while off, with its place in an order when there is one.</summary>
    /// <returns>Whether it was clicked.</returns>
    public bool Toggle(string code, bool on, float size = 24, int? order = null, string? hint = null, bool dim = false, bool outlined = false)
    {
        var padding = new Vector2(3, 3) * ImGuiHelpers.GlobalScale;
        var iconSize = new Vector2(size, size) * ImGuiHelpers.GlobalScale;
        var min = ImGui.GetCursorScreenPos();
        var max = min + iconSize + (padding * 2);
        var clicked = ImGui.InvisibleButton($"##job{code}", max - min);
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(min, max, on ? ImGui.GetColorU32(UiKit.AcceptButton) : ImGui.GetColorU32(hovered ? ImGuiCol.FrameBgHovered : ImGuiCol.FrameBg), ImGui.GetStyle().FrameRounding);
        if (outlined)
        {
            drawList.AddRect(min, max, ImGui.GetColorU32(UiKit.Green), ImGui.GetStyle().FrameRounding, ImDrawFlags.None, 2 * ImGuiHelpers.GlobalScale);
        }

        this.DrawOver(drawList, code, min + padding, iconSize, dim ? 0.25f : on || hovered || hint != null ? 1 : 0.4f);
        if (order is { } place)
        {
            var text = place.ToString(CultureInfo.InvariantCulture);
            var textSize = ImGui.CalcTextSize(text) * 0.8f;
            var radius = 7 * ImGuiHelpers.GlobalScale;
            var center = max - new Vector2(radius, radius) * 0.7f;
            drawList.AddCircleFilled(center, radius, 0xFF101010);
            drawList.AddCircle(center, radius, 0xFFB0B0B0);
            drawList.AddText(ImGui.GetFont(), ImGui.GetFontSize() * 0.8f, center - (textSize / 2), 0xFFFFFFFF, text);
        }

        if (hovered || (hint != null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)))
        {
            ImGui.SetTooltip($"{(JobCatalog.TryGetByCode(code, out var job) ? this.JobName(job) : code)}\n{hint ?? (on ? "Click to leave it out." : "Click to add it.")}");
        }

        return clicked;
    }

    /// <summary>A member's job as a small dropdown, opening <see cref="Choose"/>: its icon (a question mark for none) and an arrow.</summary>
    public bool Dropdown(string? code, float size)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var icon = size * scale;
        var min = ImGui.GetCursorScreenPos();
        var box = new Vector2(icon + (15 * scale), ImGui.GetFrameHeight());
        var clicked = ImGui.Button("##job", box);
        var drawList = ImGui.GetWindowDrawList();
        var at = min + new Vector2(2 * scale, (box.Y - icon) / 2);
        if (JobCatalog.TryGetByCode(code, out _))
        {
            this.DrawOver(drawList, code!, at, new Vector2(icon, icon), 1);
        }
        else
        {
            drawList.AddText(at + ((new Vector2(icon, icon) - ImGui.CalcTextSize("?")) / 2), ImGui.GetColorU32(UiKit.Orange), "?");
        }

        var arrow = min + new Vector2(box.X - (7 * scale), box.Y / 2);
        drawList.AddTriangleFilled(arrow + (new Vector2(-3.5f, -2) * scale), arrow + (new Vector2(3.5f, -2) * scale), arrow + (new Vector2(0, 2.5f) * scale), ImGui.GetColorU32(ImGuiCol.Text));
        return clicked;
    }

    /// <summary>Every job, a row for each role: the current one lit, and the ones they flex to outlined.</summary>
    /// <param name="flex">The jobs they flex to, a right-click adding or removing one; null when that can't be recorded.</param>
    /// <param name="hint">What picking the job does, for its tooltip.</param>
    /// <param name="busy">Shown, but not to click.</param>
    /// <returns>The job clicked, and the one right-clicked, or null.</returns>
    public (string? Picked, string? Flex) Choose(string? current, IReadOnlyList<string>? flex, Func<string, string> hint, bool busy = false)
    {
        string? picked = null;
        string? flexed = null;
        foreach (var role in JobCatalog.PfSearchJobCodes.GroupBy(code => JobCatalog.TryGetByCode(code, out var job) ? job.Role : default))
        {
            var first = true;
            foreach (var code in role)
            {
                if (!first)
                {
                    ImGui.SameLine(0, 4 * ImGuiHelpers.GlobalScale);
                }

                first = false;
                var isCurrent = string.Equals(code, current, StringComparison.OrdinalIgnoreCase);
                var min = ImGui.GetCursorScreenPos();
                using (ImRaii.Disabled(busy))
                {
                    if (this.Toggle(code, isCurrent, hint: hint(code), dim: busy, outlined: flex?.Contains(code, StringComparer.OrdinalIgnoreCase) == true))
                    {
                        picked = code;
                    }
                }

                var tile = new Vector2(30, 30) * ImGuiHelpers.GlobalScale;
                if (flex != null && !busy && !isCurrent && ImGui.IsMouseClicked(ImGuiMouseButton.Right) && ImGui.IsMouseHoveringRect(min, min + tile))
                {
                    flexed = code;
                }
            }
        }

        if (flex != null)
        {
            ImGui.TextDisabled("Right-click: a job they can flex to");
        }

        return (picked, flexed);
    }

    /// <summary>A button with a job's icon before its label.</summary>
    public bool Button(string code, string label)
    {
        var padding = ImGui.GetStyle().FramePadding;
        var min = ImGui.GetCursorScreenPos();
        var size = new Vector2(ButtonWidth(label), ImGui.GetFrameHeight());
        var clicked = ImGui.Button($"##{label}", size);
        var icon = size.Y - (4 * ImGuiHelpers.GlobalScale);
        var drawList = ImGui.GetWindowDrawList();
        this.DrawOver(drawList, code, min + new Vector2(padding.X, (size.Y - icon) / 2), new Vector2(icon, icon), 1);
        drawList.AddText(min + new Vector2(size.X - padding.X - ImGui.CalcTextSize(label).X, padding.Y), ImGui.GetColorU32(ImGuiCol.Text), label);
        return clicked;
    }

    /// <summary>Width of <see cref="Button"/>.</summary>
    public static float ButtonWidth(string label)
        => ImGui.CalcTextSize(label).X + (ImGui.GetStyle().FramePadding.X * 2) + ImGui.GetFrameHeight();

    private void DrawOver(ImDrawListPtr drawList, string code, Vector2 min, Vector2 size, float alpha)
    {
        if (JobCatalog.TryGetByCode(code, out var job))
        {
            var wrap = textures.GetFromGameIcon(new GameIconLookup(JobIconBase + job.ClassJobId)).GetWrapOrEmpty();
            drawList.AddImage(wrap.Handle, min, min + size, Vector2.Zero, Vector2.One, ImGui.GetColorU32(new Vector4(1, 1, 1, alpha)));
        }
    }

    private void Draw(IconToken token, float size)
    {
        uint? icon = token.Role is { } role ? RoleIcon(role) : token.Job is { } job ? JobIconBase + job.ClassJobId : null;
        if (icon == null)
        {
            ImGui.TextUnformatted(token.Label);
            return;
        }

        var wrap = textures.GetFromGameIcon(new GameIconLookup(icon.Value)).GetWrapOrEmpty();
        ImGui.Image(wrap.Handle, new Vector2(size, size) * ImGuiHelpers.GlobalScale);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(token.Role is { } r
                ? $"Any {JobIconSet.RoleLabel(r)} ({string.Join("/", JobIconSet.JobsOf(r))})"
                : this.JobName(token.Job!));
        }
    }

    private string JobName(JobInfo job)
    {
        if (!this.jobNames.TryGetValue(job.ClassJobId, out var name))
        {
            var sheetName = dataManager.GetExcelSheet<ClassJob>().GetRowOrDefault(job.ClassJobId)?.Name.ExtractText();
            name = string.IsNullOrEmpty(sheetName) ? job.Code : $"{char.ToUpperInvariant(sheetName[0])}{sheetName[1..]} ({job.Code})";
            this.jobNames[job.ClassJobId] = name;
        }

        return name;
    }
}
