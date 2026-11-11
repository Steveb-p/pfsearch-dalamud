using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using Tenebris.Game;
using Tenebris.Services;

namespace Tenebris.Windows;

/// <summary>
/// A compact Tenebris panel docked beside the game's Party Finder window (<c>LookingForGroup</c>) while it's open:
/// the recruitment, its slots, pending registrations and the sync button. Follows the window every frame and goes
/// when it closes. Towards the game it only reads the window's position, size and visibility.
/// </summary>
internal sealed class PartyFinderCompanionWindow : Window
{
    private const float Gap = 4;

    private readonly Configuration config;
    private readonly TenebrisSession session;
    private readonly RecruitmentPanels panels;
    private readonly IGameGui gameGui;
    private readonly Action openMainWindow;
    private Vector2 lastSize = new(320, 240);

    public PartyFinderCompanionWindow(Configuration config, TenebrisSession session, RecruitmentPanels panels, IGameGui gameGui, Action openMainWindow)
        : base("Tenebris###TenebrisPartyFinderCompanion",
            ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.AlwaysAutoResize
            | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoMove)
    {
        this.config = config;
        this.session = session;
        this.panels = panels;
        this.gameGui = gameGui;
        this.openMainWindow = openMainWindow;
        this.IsOpen = true;
        this.ShowCloseButton = false;
        this.RespectCloseHotkey = false;
        this.DisableWindowSounds = true;
        this.ForceMainWindow = true;
        this.PositionCondition = ImGuiCond.Always;
        this.SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(260, 0), MaximumSize = new Vector2(420, 900) };
    }

    /// <summary>Only while the setting is on and the Party Finder window is open and visible.</summary>
    public override bool DrawConditions()
        => this.config.ShowNextToPartyFinder && this.config.GetConnection().IsComplete
           && GameUi.IsAddonOpen(this.gameGui, PartyFinderUi.LookingForGroupAddon);

    /// <summary>Beside the Party Finder, on its right when there's room, else its left; recomputed every frame.</summary>
    public override void PreDraw()
    {
        var addon = this.gameGui.GetAddonByName(PartyFinderUi.LookingForGroupAddon);
        if (addon.IsNull)
        {
            return;
        }

        var viewport = ImGuiHelpers.MainViewport.Size;
        var right = addon.X + addon.ScaledWidth + Gap;
        var x = right + this.lastSize.X <= viewport.X ? right : Math.Max(0, addon.X - this.lastSize.X - Gap);
        this.Position = new Vector2(x, addon.Y);
    }

    public override void Draw()
    {
        this.lastSize = ImGui.GetWindowSize();
        var snapshot = this.session.GetSnapshot();
        switch (snapshot.State)
        {
            case RecruitmentState.Unknown:
                ImGui.TextDisabled(snapshot.Error ?? "Checking tenebris…");
                return;
            case RecruitmentState.NoneOpen:
                ImGui.TextUnformatted("No open recruitment.");
                if (ImGui.SmallButton("Open Tenebris"))
                {
                    this.openMainWindow();
                }

                return;
        }

        var recruitment = snapshot.Recruitment!;
        ImGui.TextUnformatted(recruitment.Title);
        if (recruitment.Full)
        {
            ImGui.SameLine();
            ImGui.TextColored(Dalamud.Interface.Colors.ImGuiColors.HealerGreen, "[Full]");
        }

        if (recruitment.Duty != null)
        {
            ImGui.TextDisabled(recruitment.Duty.Name);
        }

        this.panels.DrawSlotsTable(recruitment, compact: true);
        ImGui.Separator();
        this.panels.DrawPendingCompact(recruitment, snapshot, this.openMainWindow);
        ImGui.Separator();
        this.panels.DrawSync(snapshot, compact: true);
        if (ImGui.SmallButton("Open Tenebris"))
        {
            this.openMainWindow();
        }
    }
}
