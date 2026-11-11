using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using Tenebris.Core.Jobs;

namespace Tenebris.Windows;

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
