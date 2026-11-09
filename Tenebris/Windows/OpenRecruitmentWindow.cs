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
using Tenebris.Core.Reconciliation;
using Tenebris.Game;
using Tenebris.Services;

namespace Tenebris.Windows;

/// <summary>
/// Preview of a recruitment drafted from the leader's live listing. The leader checks the slots and edits the title,
/// notes and earliest start; its "Open recruitment" button is the only thing that sends anything to tenebris.
/// </summary>
internal sealed class OpenRecruitmentWindow : Window
{
    private readonly Configuration config;
    private readonly TenebrisSession session;

    private RecruitmentDraft? draft;
    private ListingRead? read;
    private List<OutsideMember> outsideRoster = [];
    private bool hasEarliestStart;
    private string earliestStartText = "";

    public OpenRecruitmentWindow(Configuration config, TenebrisSession session)
        : base("Open a tenebris recruitment from your listing###TenebrisOpenRecruitment")
    {
        this.config = config;
        this.session = session;
        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(480, 380),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    /// <param name="others">Party members other than the leader: their seats are left out of the draft.</param>
    public void Show(ListingRead listingRead, RecruitmentDraft newDraft, List<OutsideMember> others)
    {
        this.read = listingRead;
        this.draft = newDraft;
        this.outsideRoster = others;
        this.hasEarliestStart = false;
        this.earliestStartText = EarliestStartInput.Suggest(DateTimeOffset.Now, TimeZoneInfo.Local);
        this.session.ResetCreateStatus();
        this.session.EnsureMe();
        this.IsOpen = true;
    }

    public override void Draw()
    {
        if (this.draft is not { } d || this.read is not { } r)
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

        ImGui.TextDisabled("Title (prefilled from the duty, or the comment's first line)");

        // Duty
        ImGui.Spacing();
        ImGui.TextUnformatted("Duty: " + (d.Duty.Name ?? "none"));
        ImGui.TextDisabled(d.Duty.Explanation);

        // Leader
        ImGui.TextUnformatted($"You: {d.Leader.NameWithWorld}, slot 1 as {d.LeaderJob ?? "?"}");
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
                Util.OpenLink(this.config.GetConnection().BaseUrl);
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("Check again"))
            {
                this.session.TestConnection();
            }
        }

        // Slots
        ImGui.Spacing();
        using (var table = ImRaii.Table("##draftslots", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
        {
            if (table.Success)
            {
                ImGui.TableSetupColumn("Slot", ImGuiTableColumnFlags.WidthFixed, 40 * ImGuiHelpers.GlobalScale);
                ImGui.TableSetupColumn("Takes");
                ImGui.TableSetupColumn("From", ImGuiTableColumnFlags.WidthFixed, 150 * ImGuiHelpers.GlobalScale);
                ImGui.TableHeadersRow();
                for (var i = 0; i < d.Slots.Count; i++)
                {
                    var slot = d.Slots[i];
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted((i + 1).ToString());
                    ImGui.TableNextColumn();
                    if (slot.Jobs.Count == 0)
                    {
                        Colored(ImGuiColors.DalamudRed, "no tenebris job");
                    }
                    else
                    {
                        ImGui.TextUnformatted(PartyFinderSlotMask.DescribeCodes(slot.Jobs));
                    }

                    if (slot.DroppedJobs.Count > 0)
                    {
                        ImGui.TextDisabled("dropped: " + string.Join("/", slot.DroppedJobs));
                    }

                    ImGui.TableNextColumn();
                    ImGui.TextDisabled(slot.IsLeader ? $"seat {slot.SeatIndex + 1} (you)" : $"open seat {slot.SeatIndex + 1}");
                }
            }
        }

        var skipped = r.Listing.Seats.Count - d.Slots.Count;
        if (skipped > 0)
        {
            ImGui.TextDisabled($"{skipped} seat(s) left out: other party members' seats, and omitted seats.");
        }

        if (this.outsideRoster.Count > 0)
        {
            ImGui.TextDisabled("Already in the party (no slot): " + string.Join(", ", this.outsideRoster.Select(m => $"{m.Name}@{m.World}")));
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
                this.session.CreateRecruitment(d.ToRequest(now, characters!), this.outsideRoster);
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

    private static void Colored(Vector4 color, string text)
    {
        using (ImRaii.PushColor(ImGuiCol.Text, color))
        {
            ImGui.TextWrapped(text);
        }
    }
}
