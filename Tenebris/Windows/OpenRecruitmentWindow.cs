using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Utility;
using Tenebris.Core.Drafting;
using Tenebris.Core.Jobs;
using Tenebris.Services;

namespace Tenebris.Windows;

/// <summary>
/// Preview of a recruitment drafted from the party's listing as this client has it (your own, or for a member the
/// party's Recruitment Criteria or the party leader's listing). The leader checks the slots and edits the title,
/// notes, earliest start and positions; its "Open recruitment" button is the only thing that sends anything.
/// </summary>
internal sealed class OpenRecruitmentWindow : Window
{
    private readonly Configuration config;
    private readonly TenebrisSession session;
    private readonly JobIconRenderer icons;

    private RecruitmentDraft? draft;
    private bool hasEarliestStart;
    private string earliestStartText = "";

    public OpenRecruitmentWindow(Configuration config, TenebrisSession session, JobIconRenderer icons)
        : base("Open a tenebris recruitment from your listing###TenebrisOpenRecruitment")
    {
        this.config = config;
        this.session = session;
        this.icons = icons;
        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(480, 380),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    public void Show(RecruitmentDraft newDraft)
    {
        this.draft = newDraft;
        this.hasEarliestStart = false;
        this.earliestStartText = EarliestStartInput.Suggest(DateTimeOffset.Now, TimeZoneInfo.Local);
        this.session.ResetCreateStatus();
        this.session.EnsureMe();
        this.IsOpen = true;
    }

    public override void Draw()
    {
        if (this.draft is not { } d)
        {
            ImGui.TextDisabled("Nothing drafted. Use \"Open from my listing\" in the Tenebris window.");
            return;
        }

        var snapshot = this.session.GetSnapshot();
        if (snapshot.Create.Succeeded)
        {
            ImGui.TextColored(ImGuiColors.HealerGreen, "Recruitment opened. The Tenebris window is following it now.");
            if (ImGui.Button("Close"))
            {
                this.IsOpen = false;
            }

            return;
        }

        var now = DateTimeOffset.Now;
        var characters = snapshot.Me?.Characters;

        // Title
        var title = d.Title;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputText("##title", ref title, 400))
        {
            d.Title = title;
        }

        ImGui.TextDisabled($"Title (prefilled from the duty, or the comment's first line). Read from {d.Source}.");

        // Duty
        ImGui.Spacing();
        ImGui.TextUnformatted("Duty: " + (d.Duty.Name ?? "none"));
        ImGui.TextDisabled(d.Duty.Explanation);

        // Leader
        // The job is your seat's in the listing (what you joined as) unless it records none; both shown when they differ.
        ImGui.TextUnformatted($"You: {d.Leader.NameWithWorld}, slot 1: {d.LeaderSeatJob?.Describe() ?? "?"}");
        if (characters == null)
        {
            ImGui.TextDisabled(snapshot.MeBusy ? "Checking your tenebris characters…" : snapshot.MeError ?? "Your tenebris characters aren't loaded.");
        }
        else if (d.FindLeaderCharacter(characters) is { } character)
        {
            ImGui.TextDisabled($"Your tenebris character #{character.Id}.");
        }
        else
        {
            Colored(ImGuiColors.DalamudOrange, $"{d.Leader.NameWithWorld} isn't claimed on your tenebris account. Claim it there, then press \"Check again\".");
            if (ImGui.SmallButton("Open tenebris"))
            {
                Util.OpenLink(this.config.GetWebsiteUrl());
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("Check again"))
            {
                this.session.TestConnection();
            }
        }

        // Slots, then the occupants (each a slot of their own on tenebris, taken by them), with positions.
        ImGui.Spacing();
        using (var table = ImRaii.Table("##draftslots", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
        {
            if (table.Success)
            {
                ImGui.TableSetupColumn("#", ImGuiTableColumnFlags.WidthFixed, 22 * ImGuiHelpers.GlobalScale);
                ImGui.TableSetupColumn("Position", ImGuiTableColumnFlags.WidthFixed, 70 * ImGuiHelpers.GlobalScale);
                ImGui.TableSetupColumn("Takes");
                ImGui.TableSetupColumn("Who", ImGuiTableColumnFlags.WidthFixed, 170 * ImGuiHelpers.GlobalScale);
                ImGui.TableHeadersRow();
                for (var i = 0; i < d.Slots.Count; i++)
                {
                    var slot = d.Slots[i];
                    using var id = ImRaii.PushId($"slot{i}");
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted((i + 1).ToString());
                    ImGui.TableNextColumn();
                    this.DrawLabelCombo(d, d.SlotLabel(i), i, label => d.TrySetSlotLabel(i, label));
                    ImGui.TableNextColumn();
                    if (slot.Jobs.Count == 0)
                    {
                        Colored(ImGuiColors.DalamudRed, "no tenebris job");
                    }
                    else
                    {
                        this.icons.DrawJobs(slot.Jobs);
                    }

                    if (slot.DroppedJobs.Count > 0)
                    {
                        ImGui.TextDisabled("dropped: " + string.Join("/", slot.DroppedJobs));
                    }

                    ImGui.TableNextColumn();
                    ImGui.TextDisabled(slot.IsLeader ? "you" : "open");
                }

                for (var i = 0; i < d.Occupants.Count; i++)
                {
                    var occupant = d.Occupants[i];
                    var labelIndex = d.Slots.Count + i;
                    using var id = ImRaii.PushId($"occupant{i}");
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted((labelIndex + 1).ToString());
                    ImGui.TableNextColumn();
                    this.DrawLabelCombo(d, d.OccupantLabel(i), labelIndex, label => d.TrySetOccupantLabel(i, label));
                    ImGui.TableNextColumn();
                    this.icons.DrawJob(occupant.Job);
                    if (i < d.OccupantSeatJobs.Count)
                    {
                        ImGui.SameLine();
                        ImGui.AlignTextToFramePadding();
                        ImGui.TextDisabled(d.OccupantSeatJobs[i].Describe());
                    }

                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted(occupant.NameWithWorld);
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip("Already in the party: a slot of their own, taken by them.");
                    }
                }
            }
        }

        // Notes
        ImGui.Spacing();
        var notes = d.Notes;
        if (ImGui.InputTextMultiline("##notes", ref notes, 8000, new Vector2(-1, 70 * ImGuiHelpers.GlobalScale)))
        {
            d.Notes = notes;
        }

        ImGui.TextDisabled("Notes (prefilled from the listing's comment)");

        // Earliest start
        ImGui.Spacing();
        ImGui.Checkbox("Won't start before", ref this.hasEarliestStart);
        if (this.hasEarliestStart)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(140 * ImGuiHelpers.GlobalScale);
            ImGui.InputText("##earliest", ref this.earliestStartText, 32);
            ImGui.SameLine();
            if (EarliestStartInput.TryParse(this.earliestStartText, TimeZoneInfo.Local, out var earliest, out var parseError))
            {
                d.EarliestStart = earliest;
                ImGui.TextDisabled($"your time (UTC{earliest:zzz})");
            }
            else
            {
                d.EarliestStart = null;
                Colored(ImGuiColors.DalamudRed, parseError);
            }
        }
        else
        {
            d.EarliestStart = null;
        }

        // Problems and sending
        ImGui.Separator();
        foreach (var warning in d.Warnings)
        {
            Colored(ImGuiColors.DalamudYellow, warning);
        }

        var problems = d.Problems(now, characters).ToList();
        if (this.hasEarliestStart && d.EarliestStart == null)
        {
            problems.Add("Fix the earliest start, or untick it.");
        }

        foreach (var problem in problems)
        {
            Colored(ImGuiColors.DalamudRed, problem);
        }

        using (ImRaii.Disabled(problems.Count > 0 || snapshot.Create.Busy || characters == null))
        {
            if (ImGui.Button(snapshot.Create.Busy ? "Opening…" : "Open recruitment"))
            {
                this.session.CreateRecruitment(d.ToRequest(now, characters!));
            }
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            this.IsOpen = false;
        }

        if (snapshot.Create.Error != null)
        {
            Colored(ImGuiColors.DalamudRed, snapshot.Create.Error);
            foreach (var violation in snapshot.Create.Violations)
            {
                Colored(ImGuiColors.DalamudRed, $"  {violation.Path}: {violation.Message}");
            }
        }
    }

    /// <summary>A position combo: none, or one of the eight not given to another slot.</summary>
    private void DrawLabelCombo(RecruitmentDraft d, string? current, int labelIndex, Func<string?, bool> set)
    {
        ImGui.SetNextItemWidth(64 * ImGuiHelpers.GlobalScale);
        using var combo = ImRaii.Combo("##label", current ?? "-");
        if (!combo.Success)
        {
            return;
        }

        if (ImGui.Selectable("-", current == null))
        {
            set(null);
        }

        foreach (var position in Positions.All)
        {
            var free = d.IsLabelFree(position, labelIndex);
            using (ImRaii.Disabled(!free))
            {
                if (ImGui.Selectable(position + (free ? "" : " (taken)"), position == current) && free)
                {
                    set(position);
                }
            }

            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.SetTooltip(string.Join("/", Positions.JobsOf(position)));
            }
        }
    }

    private static void Colored(Vector4 color, string text)
    {
        using (ImRaii.PushColor(ImGuiCol.Text, color))
        {
            ImGui.TextWrapped(text);
        }
    }
}
