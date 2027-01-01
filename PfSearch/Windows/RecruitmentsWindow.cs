using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Utility;
using PfSearch.Core.Model;
using PfSearch.Core.Ui;
using PfSearch.Services;

namespace PfSearch.Windows;

/// <summary>The token owner's open recruitments, on now and planned: a search over them, and a click shows one in the main window.</summary>
internal sealed class RecruitmentsWindow : Window
{
    private readonly Configuration config;
    private readonly PfSearchSession session;
    private readonly RecruitmentPanels panels;
    private readonly Action openMainWindow;
    private string search = "";
    private string? planError;

    public RecruitmentsWindow(Configuration config, PfSearchSession session, RecruitmentPanels panels, Action openMainWindow)
        : base("Your recruitments###TenebrisRecruitments")
    {
        this.config = config;
        this.session = session;
        this.panels = panels;
        this.openMainWindow = openMainWindow;
        this.Size = new Vector2(560, 380);
        this.SizeCondition = ImGuiCond.FirstUseEver;
        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(460, 220),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    public void Show()
    {
        this.IsOpen = true;
        this.BringToFront();
    }

    public override void OnOpen()
    {
        this.search = "";
        this.planError = null;
        this.session.CheckIfStale();
    }

    public override void Draw()
    {
        if (!this.config.GetConnection().IsComplete)
        {
            UiText.Wrapped(UiKit.Orange, "Paste your plugin token in Settings first (/pfsearch settings).");
            return;
        }

        var shown = this.session.Shown.GetSnapshot();
        var all = shown.Recruitments;
        var found = PartyRecruitment.Search(all, this.search);
        this.DrawSearch();
        var footer = ImGui.GetFrameHeightWithSpacing() + (ImGui.GetStyle().ItemSpacing.Y * 2) + 1
                     + (this.planError is { } reason ? ImGui.CalcTextSize(reason, false, ImGui.GetContentRegionAvail().X).Y + ImGui.GetStyle().ItemSpacing.Y : 0);
        using (var body = ImRaii.Child("##body", new Vector2(0, -footer)))
        {
            if (body.Success)
            {
                this.DrawBody(shown, all, found);
            }
        }

        ImGui.Separator();
        if (this.planError is { } error)
        {
            UiText.Error(error);
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled(this.search.Length > 0 ? $"{found.Count} of {all.Count}" : "");
        UiKit.RightAligned("##plan", () =>
        {
            this.panels.DrawPlanFromListing(ref this.planError);
            ImGui.SameLine();
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.ExternalLinkAlt, "Plan another on pfsear.ch"))
            {
                Util.OpenLink(WebsiteLinks.NewRecruitment(this.config.GetWebsiteUrl()));
            }

            UiKit.Tooltip("Opens the form on the website, to fill in yourself.");
        });
    }

    private void DrawSearch()
    {
        var clear = this.search.Length > 0;
        ImGui.SetNextItemWidth(clear ? -(UiKit.IconButtonWidth(FontAwesomeIcon.Times) + ImGui.GetStyle().ItemSpacing.X) : -1);
        ImGui.InputTextWithHint("##search", "Search by title or duty", ref this.search, 100);
        if (!clear)
        {
            return;
        }

        ImGui.SameLine();
        if (UiKit.IconButton("##clear", FontAwesomeIcon.Times, "Clear the search"))
        {
            this.search = "";
        }
    }

    private void DrawBody(SessionSnapshot shown, IReadOnlyList<LedRecruitment> all, IReadOnlyList<LedRecruitment> found)
    {
        if (all.Count == 0)
        {
            var party = this.session.GetSnapshot();
            if (party.Error is { } error)
            {
                UiText.Error(error);
            }
            else
            {
                ImGui.TextDisabled(party.State == RecruitmentState.NoneOpen ? "You have no open recruitments." : "Checking pfsear.ch…");
            }

            return;
        }

        if (found.Count == 0)
        {
            UiText.Wrapped(UiKit.Grey, $"None of your {all.Count} recruitments matches \"{this.search}\".");
            if (ImGui.Button("Clear search"))
            {
                this.search = "";
            }

            return;
        }

        this.DrawTable(shown, found);
    }

    private void DrawTable(SessionSnapshot shown, IReadOnlyList<LedRecruitment> found)
    {
        using var table = ImRaii.Table("##recruitments", 4, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY);
        if (!table.Success)
        {
            return;
        }

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Recruitment", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Starts", ImGuiTableColumnFlags.WidthFixed, MathF.Max(ImGui.CalcTextSize("Wed 30 Dec 00:00").X, ImGui.CalcTextSize("for about 2 h 30 min").X));
        ImGui.TableSetupColumn("Party", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("Party").X);
        ImGui.TableSetupColumn("Pending", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("Pending").X);
        ImGui.TableHeadersRow();
        var now = DateTimeOffset.UtcNow;
        var height = ImGui.GetTextLineHeightWithSpacing() * 2;
        using var disabled = ImRaii.Disabled(shown.Acting);
        foreach (var recruitment in found)
        {
            using var id = ImRaii.PushId(recruitment.Id.ToString());
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var at = ImGui.GetCursorPos();
            if (ImGui.Selectable("##pick", recruitment.Id == shown.Recruitment?.Id, ImGuiSelectableFlags.SpanAllColumns, new Vector2(0, height)))
            {
                this.session.PickRecruitment(recruitment.Id);
                this.openMainWindow();
            }

            UiKit.Tooltip(recruitment.Describe());
            ImGui.SetCursorPos(at);
            ImGui.TextUnformatted(recruitment.Title);
            ImGui.TextDisabled(recruitment.Duty?.Name ?? "No duty");
            ImGui.TableNextColumn();
            using (ImRaii.PushColor(ImGuiCol.Text, recruitment.Live ? UiKit.Green : recruitment.IsWaitingToStart(now) ? UiKit.Orange : UiKit.Grey))
            {
                ImGui.TextUnformatted(recruitment.Starts(now));
            }

            if (PlannedDuration.About(recruitment.Duration) is { } about)
            {
                ImGui.TextDisabled(about);
            }

            ImGui.TableNextColumn();
            ImGui.TextDisabled($"{recruitment.Taken}/{recruitment.Slots}");
            ImGui.TableNextColumn();
            if (recruitment.Pending > 0)
            {
                UiKit.Chip(recruitment.Pending.ToString(), UiKit.Violet);
            }
        }
    }
}
