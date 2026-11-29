using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using Tenebris.Core.Drafting;
using Tenebris.Core.Model;
using Tenebris.Core.Ui;
using Tenebris.Game;
using Tenebris.Services;

namespace Tenebris.Windows;

/// <summary>
/// A compact Tenebris panel: the recruitment, its slots, pending registrations and the sync button.
/// </summary>
/// <remarks>
/// <para>Docked (the default), it sits beside the party's own Party Finder windows: Recruitment Criteria
/// (<c>LookingForGroupCondition</c>), or the details (<c>LookingForGroupDetail</c>) of the current party leader's
/// listing, not the list on its own. It follows the window it's anchored to every frame and goes when that closes;
/// towards the game it only reads the windows' position, size and visibility (and which listing the details show).</para>
/// <para>Detached (<see cref="Configuration.DetachedPanel"/>: its pin button, the setting, or <c>/tenebris panel</c>),
/// it stays open on its own wherever it's dragged, can be collapsed to its title bar (which counts pending
/// registrations), and offers to open Recruitment Criteria (or your listing) when neither is open, or a recruitment
/// when none is. Closing it docks it again.</para>
/// </remarks>
internal sealed class PartyFinderCompanionWindow : Window, IDisposable
{
    private static readonly string[] AnchorAddons = [PartyFinderUi.ConditionAddon, PartyFinderUi.DetailAddon];

    private const float Gap = 4;

    private const ImGuiWindowFlags DockedFlags = ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings
        | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoMove;

    // Without NoSavedSettings, ImGui remembers where it was dragged and whether it's collapsed.
    private const ImGuiWindowFlags DetachedFlags = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing;

    private const string WindowId = "###TenebrisPartyFinderCompanion";

    private readonly Configuration config;
    private readonly Action saveConfig;
    private readonly TenebrisSession session;
    private readonly RecruitmentPanels panels;
    private readonly IGameGui gameGui;
    private readonly Action openMainWindow;
    private readonly IAddonLifecycle addonLifecycle;
    private readonly ListingCapture listingCapture;
    private readonly TitleBarButton pinButton;
    private Vector2 lastSize = new(320, 240);
    private DateTimeOffset? criteriaOpenedAt;
    private DateTimeOffset? detailsOpenedAt;
    private string? anchor;
    private bool shown;

    public PartyFinderCompanionWindow(
        Configuration config,
        Action saveConfig,
        TenebrisSession session,
        RecruitmentPanels panels,
        IGameGui gameGui,
        IAddonLifecycle addonLifecycle,
        ListingCapture listingCapture,
        Action openMainWindow)
        : base("Tenebris" + WindowId, DockedFlags)
    {
        this.config = config;
        this.saveConfig = saveConfig;
        this.session = session;
        this.panels = panels;
        this.gameGui = gameGui;
        this.openMainWindow = openMainWindow;
        this.addonLifecycle = addonLifecycle;
        this.listingCapture = listingCapture;
        addonLifecycle.RegisterListener(AddonEvent.PostSetup, AnchorAddons, this.OnAnchorOpened);
        this.pinButton = new TitleBarButton
        {
            Click = _ => this.SetDetached(!this.config.DetachedPanel),
            ShowTooltip = () => ImGui.SetTooltip(this.config.DetachedPanel
                ? "Put it back beside your party's Party Finder windows (it goes until one opens)."
                : "Detach: keep this panel open on its own, wherever you drag it."),
            IconOffset = new Vector2(2, 1),
        };
        this.TitleBarButtons.Add(this.pinButton);
        this.IsOpen = true;
        this.ShowCloseButton = false;
        this.RespectCloseHotkey = false;
        this.DisableWindowSounds = true;
        this.ForceMainWindow = true;
        this.PositionCondition = ImGuiCond.Always;
        this.SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(260, 0), MaximumSize = new Vector2(420, 900) };
    }

    public void Dispose() => this.addonLifecycle.UnregisterListener(this.OnAnchorOpened);

    /// <summary>Detaches the panel (it shows on its own, where it is) or docks it again (beside the Party Finder windows).</summary>
    public void SetDetached(bool detached)
    {
        this.config.DetachedPanel = detached;
        this.saveConfig();
        this.IsOpen = true;
    }

    /// <summary>Closing the detached panel docks it: it's still there beside the Party Finder windows.</summary>
    public override void OnClose()
    {
        if (this.config.DetachedPanel)
        {
            this.SetDetached(false);
        }

        this.IsOpen = true;
    }

    /// <summary>Detached, whenever tenebris is set up; docked, only while the setting is on and one of the party's own Party Finder windows is open.</summary>
    public override bool DrawConditions()
    {
        var detached = this.config.DetachedPanel;
        this.Flags = detached ? DetachedFlags : DockedFlags;
        this.ShowCloseButton = detached;

        // Docked it's never collapsed, even if it was when detached.
        this.Collapsed = detached ? null : false;
        this.CollapsedCondition = ImGuiCond.Always;
        this.WindowName = Title(this.session.GetSnapshot()) + WindowId;
        this.pinButton.Icon = detached ? FontAwesomeIcon.Anchor : FontAwesomeIcon.ExternalLinkAlt;
        this.anchor = null;
        if (detached)
        {
            // Left where it was; ImGui keeps it wherever it's dragged from here on.
            this.Position = null;
        }

        if (!this.config.GetConnection().IsComplete)
        {
            this.shown = false;
            return false;
        }

        var kind = !detached && this.config.ShowNextToPartyFinder ? this.ChooseAnchor() : CompanionAnchorKind.None;
        this.anchor = kind switch
        {
            CompanionAnchorKind.Criteria => PartyFinderUi.ConditionAddon,
            CompanionAnchorKind.Details => PartyFinderUi.DetailAddon,
            _ => null,
        };
        var shows = CompanionAnchor.Shows(detached, this.config.ShowNextToPartyFinder, kind);
        if (shows && !this.shown)
        {
            this.session.CheckIfStale();
        }

        this.shown = shows;
        return shows;
    }

    private static string Title(SessionSnapshot snapshot)
        => CompanionAnchor.Title(snapshot.State == RecruitmentState.Open ? snapshot.Recruitment!.Registrations.Count(r => r.IsPending) : 0);

    private CompanionAnchorKind ChooseAnchor()
    {
        var criteriaOpen = GameUi.IsAddonOpen(this.gameGui, PartyFinderUi.ConditionAddon);
        var detailsOpen = GameUi.IsAddonOpen(this.gameGui, PartyFinderUi.DetailAddon);
        return CompanionAnchor.Choose(
            criteriaOpen,
            detailsOpen,
            detailsOpen && this.listingCapture.DetailsShowPartyLeadersListing(),
            this.criteriaOpenedAt,
            this.detailsOpenedAt);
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
                ImGui.Separator();
                this.DrawFooter(null, snapshot);
                return;
            case RecruitmentState.NoneOpen:
                this.DrawNoRecruitment(snapshot);
                return;
        }

        var recruitment = snapshot.Recruitment!;
        this.panels.DrawTitle(recruitment.Title);
        if (recruitment.Full || recruitment.IsClosedAt(DateTimeOffset.UtcNow))
        {
            ImGui.SameLine();
            UiKit.Chip(recruitment.IsClosedAt(DateTimeOffset.UtcNow) ? "Closed" : "Full", recruitment.IsClosedAt(DateTimeOffset.UtcNow) ? UiKit.Red : UiKit.Green);
        }

        if (recruitment.Duty != null)
        {
            ImGui.TextDisabled(recruitment.Duty.Name);
        }

        this.panels.DrawPassword(recruitment, snapshot, compact: true);
        var counts = this.panels.SlotCountsText(recruitment);
        UiKit.RightAligned("##counts", () =>
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled(counts);
        });

        this.panels.DrawSlotsCompact(recruitment, snapshot);
        ImGui.Separator();
        this.panels.DrawPendingCompact(recruitment, snapshot, this.openMainWindow);
        ImGui.Separator();
        var view = this.panels.CurrentView(recruitment);
        this.panels.DrawListingStatusCompact(view);
        this.panels.DrawFreshnessCompact(view, snapshot);
        this.panels.DrawOpenPartyFinder();
        this.panels.DrawSync(snapshot, compact: true);
        ImGui.Separator();
        if (this.panels.CloseRequested(recruitment))
        {
            this.panels.DrawCloseConfirmation(recruitment);
            return;
        }

        this.DrawFooter(recruitment, snapshot);
    }

    private void DrawNoRecruitment(SessionSnapshot snapshot)
    {
        RecruitmentPanels.DrawClosed(snapshot);
        ImGui.TextUnformatted("No open recruitment.");
        var source = this.panels.DraftSource();
        this.panels.DrawOpenFromListing(source, primary: true);
        ImGui.SameLine();
        this.panels.DrawOpenOnWebsite(source, "On tenebris");
        if (source.Kind == SyncSourceKind.None)
        {
            UiText.Wrapped(UiKit.Grey, source.Reason);
        }

        if (this.panels.OpenFromListingError is { } error)
        {
            UiText.Error(error);
        }

        this.panels.DrawOpenPartyFinder();
        ImGui.Separator();
        this.DrawFooter(null, snapshot);
    }

    /// <summary>Open the window, the recruitment on tenebris and Refresh as icons, when it was checked, and Close.</summary>
    private void DrawFooter(Recruitment? recruitment, SessionSnapshot snapshot)
    {
        if (UiKit.IconButton("##openMain", FontAwesomeIcon.WindowMaximize, "Opens the plugin's Tenebris window."))
        {
            this.openMainWindow();
        }

        if (recruitment != null)
        {
            ImGui.SameLine(0, 4 * UiKit.Scale);
            var url = WebsiteLinks.Recruitment(this.config.GetWebsiteUrl(), recruitment.Id);
            if (UiKit.IconButton("##browser", FontAwesomeIcon.ExternalLinkAlt, "Opens this recruitment on the tenebris website:\n" + url))
            {
                Util.OpenLink(url);
            }
        }

        ImGui.SameLine(0, 4 * UiKit.Scale);
        this.panels.DrawRefreshButton();
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled(RecruitmentPanels.CheckedText(snapshot, withNext: false).Replace("checked ", ""));
        UiKit.Tooltip(RecruitmentPanels.CheckedText(snapshot, withNext: true)
                      + (this.config.BackgroundChecks ? "" : "\nAuto-refresh is off (in the Tenebris window)."));
        if (recruitment == null)
        {
            return;
        }

        const string close = "Close…";
        UiKit.RightAligned("##close", () =>
        {
            using (ImRaii.PushColor(ImGuiCol.Button, Vector4.Zero).Push(ImGuiCol.Text, UiKit.Grey))
            {
                this.panels.DrawCloseButton(recruitment, snapshot, close);
            }
        });

        if (!snapshot.Close.Busy && snapshot.Close is { Failed: true, Message: { } closeError })
        {
            UiText.Error(closeError);
        }
    }
}
