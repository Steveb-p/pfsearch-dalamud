using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using PfSearch.Core.Model;
using PfSearch.Services;

namespace PfSearch.Windows;

/// <summary>Who did what in the recruitment the main window shows, the latest first.</summary>
internal sealed class HistoryWindow : Window
{
    private readonly Configuration config;
    private readonly ConnectPanel connect;
    private readonly PfSearchSession session;
    private readonly HistoryLoader history;

    public HistoryWindow(Configuration config, ConnectPanel connect, PfSearchSession session, HistoryLoader history)
        : base("History###TenebrisHistory")
    {
        this.config = config;
        this.connect = connect;
        this.session = session;
        this.history = history;
        this.Size = new Vector2(560, 340);
        this.SizeCondition = ImGuiCond.FirstUseEver;
        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(420, 180),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    public void Show()
    {
        this.IsOpen = true;
        this.BringToFront();
    }

    public override void OnOpen() => this.history.Reload();

    public override void Draw()
    {
        if (!this.config.GetConnection().IsComplete)
        {
            this.connect.DrawInstead("see who did what");
            return;
        }

        var snapshot = this.session.Shown.GetSnapshot();
        if (snapshot.State != RecruitmentState.Open || snapshot.Recruitment is not { } recruitment)
        {
            if (snapshot.Error is { } checkError)
            {
                UiText.Error(checkError);
                return;
            }

            ImGui.TextDisabled(snapshot.State == RecruitmentState.Unknown ? "Checking pfsear.ch…" : "You have no open recruitment to show the history of.");
            return;
        }

        var status = this.history.For(recruitment);
        ImGui.TextUnformatted(recruitment.Title);
        if (status is { Busy: true, Entries: not null })
        {
            UiKit.RightAligned("##refreshing", () => ImGui.TextDisabled("Refreshing…"));
        }

        ImGui.Separator();
        this.DrawHistory(status);
    }

    private void DrawHistory(HistoryStatus status)
    {
        if (status.Error is { } error)
        {
            UiText.Error(error);
            if (ImGui.Button("Try again"))
            {
                this.history.Reload();
            }
        }

        if (status.Entries is not { } entries)
        {
            if (status.Busy)
            {
                ImGui.TextDisabled("Loading the history…");
            }

            return;
        }

        if (entries.Count == 0)
        {
            UiText.Wrapped(UiKit.Grey, "Nothing yet. What people do in this recruitment from now on shows up here.");
            return;
        }

        DrawEntries(entries);
    }

    private static void DrawEntries(IReadOnlyList<HistoryEntry> entries)
    {
        using var table = ImRaii.Table("##history", 3, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY);
        if (!table.Success)
        {
            return;
        }

        var markWidth = entries.Select(e => e.Mark).Distinct().Max(m => Describe(m) is { } mark ? UiKit.ChipWidth(mark.Label) : 0);
        ImGui.TableSetupColumn("##at", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("30 Dec 00:00").X);
        ImGui.TableSetupColumn("##text", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("##mark", ImGuiTableColumnFlags.WidthFixed, MathF.Max(1, markWidth));
        foreach (var entry in entries)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled(UiText.Ago(entry.At));
            UiKit.Tooltip(entry.At.ToLocalTime().ToString("ddd d MMM HH:mm"));
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextWrapped(entry.Text);
            ImGui.TableNextColumn();
            if (Describe(entry.Mark) is { } mark)
            {
                UiKit.Chip(mark.Label, mark.Color, mark.Tooltip);
            }
        }
    }

    private static (string Label, Vector4 Color, string Tooltip)? Describe(HistoryMark mark) => mark switch
    {
        HistoryMark.AnsweredForThem => ("Answered for them", UiKit.Yellow, "Not the person who was asked"),
        HistoryMark.DifferentAccount => ("Different account", UiKit.Yellow, "The account signed in doesn't have the character that was asked"),
        HistoryMark.Plugin => ("Plugin", UiKit.Grey, "Done in the plugin"),
        _ => null,
    };
}
