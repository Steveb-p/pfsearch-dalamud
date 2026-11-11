using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using Tenebris.Core.Ui;
using Tenebris.Game;
using Tenebris.Services;

namespace Tenebris.Windows;

/// <summary>
/// A compact Tenebris panel docked beside the party's own Party Finder windows: Recruitment Criteria
/// (<c>LookingForGroupCondition</c>), or the details (<c>LookingForGroupDetail</c>) of the current party leader's
/// listing. Not the list on its own. Shows the recruitment, its slots, pending registrations and the sync button;
/// follows the window it's anchored to every frame and goes when that closes. Towards the game it only reads the
/// windows' position, size and visibility (and which listing the details show).
/// </summary>
internal sealed class PartyFinderCompanionWindow : Window, IDisposable
{
    private static readonly string[] AnchorAddons = [PartyFinderUi.ConditionAddon, PartyFinderUi.DetailAddon];

    private const float Gap = 4;

    private readonly Configuration config;
    private readonly TenebrisSession session;
    private readonly RecruitmentPanels panels;
    private readonly IGameGui gameGui;
    private readonly Action openMainWindow;
    private readonly IAddonLifecycle addonLifecycle;
    private readonly ListingCapture listingCapture;
    private Vector2 lastSize = new(320, 240);
    private DateTimeOffset? criteriaOpenedAt;
    private DateTimeOffset? detailsOpenedAt;
    private string? anchor;

    public PartyFinderCompanionWindow(
        Configuration config,
        TenebrisSession session,
        RecruitmentPanels panels,
        IGameGui gameGui,
        IAddonLifecycle addonLifecycle,
        ListingCapture listingCapture,
        Action openMainWindow)
        : base("Tenebris###TenebrisPartyFinderCompanion",
            ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.AlwaysAutoResize
            | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoMove)
    {
        this.config = config;
        this.session = session;
        this.panels = panels;
        this.gameGui = gameGui;
        this.openMainWindow = openMainWindow;
        this.addonLifecycle = addonLifecycle;
        this.listingCapture = listingCapture;
        addonLifecycle.RegisterListener(AddonEvent.PostSetup, AnchorAddons, this.OnAnchorOpened);
        this.IsOpen = true;
        this.ShowCloseButton = false;
        this.RespectCloseHotkey = false;
        this.DisableWindowSounds = true;
        this.ForceMainWindow = true;
        this.PositionCondition = ImGuiCond.Always;
        this.SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(260, 0), MaximumSize = new Vector2(420, 900) };
    }

    public void Dispose() => this.addonLifecycle.UnregisterListener(this.OnAnchorOpened);

    /// <summary>Only while the setting is on and one of the party's own Party Finder windows is open.</summary>
    public override bool DrawConditions()
    {
        this.anchor = null;
        if (!this.config.ShowNextToPartyFinder || !this.config.GetConnection().IsComplete)
        {
            return false;
        }

        var criteriaOpen = GameUi.IsAddonOpen(this.gameGui, PartyFinderUi.ConditionAddon);
        var detailsOpen = GameUi.IsAddonOpen(this.gameGui, PartyFinderUi.DetailAddon);
        var kind = CompanionAnchor.Choose(
            criteriaOpen,
            detailsOpen,
            detailsOpen && this.listingCapture.DetailsShowPartyLeadersListing(),
            this.criteriaOpenedAt,
            this.detailsOpenedAt);
        this.anchor = kind switch
        {
            CompanionAnchorKind.Criteria => PartyFinderUi.ConditionAddon,
            CompanionAnchorKind.Details => PartyFinderUi.DetailAddon,
            _ => null,
        };
        return this.anchor != null;
    }

    private void OnAnchorOpened(AddonEvent type, AddonArgs args)
    {
        if (args.AddonName == PartyFinderUi.ConditionAddon)
        {
            this.criteriaOpenedAt = DateTimeOffset.UtcNow;
        }
        else
        {
            this.detailsOpenedAt = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>Beside the window it's anchored to, on its right when there's room, else its left; recomputed every frame.</summary>
    public override void PreDraw()
    {
        if (this.anchor == null)
        {
            return;
        }

        var addon = this.gameGui.GetAddonByName(this.anchor);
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

        this.panels.DrawPassword(recruitment, snapshot, compact: true);
        this.panels.DrawSlotsTable(recruitment, compact: true);
        ImGui.Separator();
        this.panels.DrawPendingCompact(recruitment, snapshot, this.openMainWindow);
        ImGui.Separator();
        var view = this.panels.CurrentView(recruitment);
        this.panels.DrawListingStatusCompact(view);
        this.panels.DrawFreshness(view, snapshot, compact: true);
        this.panels.DrawSync(snapshot, compact: true);
        if (ImGui.SmallButton("Open Tenebris"))
        {
            this.openMainWindow();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("Opens the plugin's Tenebris window.");
        }

        ImGui.SameLine();
        UiText.OpenInBrowserButton(WebsiteLinks.Recruitment(this.config.GetWebsiteUrl(), recruitment.Id));
    }
}
