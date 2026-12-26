using System;
using System.Collections.Generic;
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
using Tenebris.Core.Jobs;
using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;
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

    private const int PlannedShown = 3;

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
    private readonly SavedPartyListingWriter partyWriter;
    private readonly HashSet<int> guests = [];
    private readonly TitleBarButton pinButton;
    private int? savedPartyId;
    private HashSet<int>? coming;
    private SavedPartyWrite? lastWrite;
    private bool partiesRequested;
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
        SavedPartyListingWriter partyWriter,
        Action openMainWindow)
        : base("pfsear.ch" + WindowId, DockedFlags)
    {
        this.config = config;
        this.saveConfig = saveConfig;
        this.session = session;
        this.panels = panels;
        this.gameGui = gameGui;
        this.openMainWindow = openMainWindow;
        this.addonLifecycle = addonLifecycle;
        this.listingCapture = listingCapture;
        this.partyWriter = partyWriter;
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

    /// <summary>Opens the Saved parties window, on the party when one is given.</summary>
    public Action<int?>? OpenSavedParties { get; set; }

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
        this.WindowName = Title(this.session.GetPartyRecruitment().Recruitment) + WindowId;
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

    private static string Title(Recruitment? partys)
        => CompanionAnchor.Title(partys?.Registrations.Count(r => r.IsPending) ?? 0);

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
                ImGui.TextDisabled(snapshot.Error ?? (this.session.LoggedIn ? "Checking pfsear.ch…" : "Log in to a character to check pfsear.ch."));
                ImGui.Separator();
                this.DrawFooter(null, snapshot);
                return;
            case RecruitmentState.NoneOpen:
                this.DrawNoRecruitment(snapshot);
                return;
        }

        var recruitment = snapshot.Recruitment!;
        if (this.session.OtherCharacter(recruitment) is { } characters)
        {
            this.DrawOtherCharacters(recruitment, characters, snapshot);
            return;
        }

        if (!this.session.IsForParty(recruitment))
        {
            this.DrawNoRecruitment(snapshot);
            return;
        }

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

        if (this.panels.OpenFromListingError is { } error)
        {
            UiText.Error(error);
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
        var view = this.panels.CurrentView(recruitment);
        var behind = view is { TenebrisUpToDate: false } or { NeedsJob: true } || snapshot.Sync.Busy || this.panels.SyncFailed(snapshot);
        var differs = view is { ListingMatches: false } || (view != null && this.panels.Applying);
        if (differs)
        {
            ImGui.Separator();
            this.panels.DrawListingStatusCompact(view);
            if (view!.IsOwner || this.panels.Applying)
            {
                this.panels.DrawApplyButton(recruitment, view);
            }

            this.panels.DrawApplyStatus();
        }

        // The other way round, for a listing changed on purpose; with none up there's nothing to take over.
        if (behind || (differs && !this.panels.Applying && view is { ListingActive: true } or { IsOwner: false }))
        {
            if (behind)
            {
                ImGui.Separator();
            }

            this.panels.DrawFreshnessCompact(view, snapshot);
            this.panels.DrawWithoutSlot(view);
            this.panels.DrawSyncButton(snapshot, behind || view is { IsOwner: false } ? "Update pfsear.ch" : "Update pfsear.ch instead", primary: true);
            this.panels.DrawSyncOutcome(snapshot);
        }

        this.panels.DrawSyncConfirmation();

        this.panels.DrawOpenPartyFinder();
        ImGui.Separator();
        if (this.panels.CloseRequested(recruitment))
        {
            this.panels.DrawCloseConfirmation(recruitment);
            return;
        }

        this.DrawFooter(recruitment, snapshot);
    }

    /// <summary>The recruitment is for another of the player's characters: to open one for this character instead, or close it.</summary>
    private void DrawOtherCharacters(Recruitment recruitment, (CharacterName Owner, CharacterName Current) characters, SessionSnapshot snapshot)
    {
        this.panels.DrawTitle(recruitment.Title);
        RecruitmentPanels.DrawOtherCharacter(recruitment, characters);
        this.panels.DrawOpenForCharacter(characters.Current);
        if (this.panels.OpenFromListingError is { } draftError)
        {
            UiText.Error(draftError);
        }

        if (snapshot.Close is { Failed: true, Message: { } error })
        {
            UiText.Error(error);
        }

        this.panels.DrawOpenPartyFinder();
        ImGui.Separator();
        if (this.panels.CloseRequested(recruitment))
        {
            this.panels.DrawCloseConfirmation(recruitment);
            return;
        }

        this.DrawFooter(recruitment, snapshot);
    }

    /// <summary>With only recruitments for later: the next ones, for the leader to say this party is for one of them.</summary>
    private void DrawPlanned(SessionSnapshot snapshot)
    {
        ImGui.TextUnformatted("None of your recruitments is on now.");
        if (snapshot.Recruitments.Count == 0)
        {
            ImGui.TextDisabled("Loading the planned ones…");
            ImGui.Separator();
            return;
        }

        ImGui.TextDisabled("Is this party for one of them?");
        using (var table = ImRaii.Table("##planned", 2, ImGuiTableFlags.RowBg))
        {
            if (table.Success)
            {
                const string use = "Use for this party";
                ImGui.TableSetupColumn("recruitment", ImGuiTableColumnFlags.WidthFixed, 210 * UiKit.Scale);
                ImGui.TableSetupColumn("use", ImGuiTableColumnFlags.WidthFixed, UiKit.ButtonWidth(use));
                foreach (var recruitment in snapshot.Recruitments.Take(PlannedShown))
                {
                    using var id = ImRaii.PushId(recruitment.Id.ToString());
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(recruitment.Title);
                    UiKit.Tooltip(recruitment.Describe());
                    ImGui.TextDisabled(recruitment.Starts(DateTimeOffset.UtcNow));
                    ImGui.TableNextColumn();
                    using (ImRaii.Disabled(snapshot.Acting))
                    {
                        if (ImGui.Button(use))
                        {
                            this.session.UseForParty(recruitment.Id);
                        }
                    }

                    UiKit.Tooltip("Compares your party and its listing with this recruitment, before its start too.");
                }
            }
        }

        if (snapshot.Recruitments.Count > PlannedShown)
        {
            ImGui.TextDisabled($"{snapshot.Recruitments.Count - PlannedShown} more in the pfsear.ch window.");
        }

        ImGui.Separator();
    }

    private void DrawNoRecruitment(SessionSnapshot snapshot)
    {
        RecruitmentPanels.DrawClosed(snapshot);
        if (snapshot.Recruitment == null)
        {
            ImGui.TextUnformatted("No open recruitment.");
        }
        else
        {
            this.DrawPlanned(snapshot);
        }

        var source = this.panels.DraftSource();
        this.panels.DrawOpenFromListing(source, primary: true);
        ImGui.SameLine();
        this.panels.DrawOpenOnWebsite(source, "On pfsear.ch");
        if (source.Kind == SyncSourceKind.None)
        {
            UiText.Wrapped(UiKit.Grey, source.Reason);
        }

        if (this.panels.OpenFromListingError is { } error)
        {
            UiText.Error(error);
        }

        this.panels.DrawOpenPartyFinder();
        if (this.partyWriter.CanSetUp(out _, out _))
        {
            ImGui.Separator();
            this.DrawSavedPartySetUp(snapshot);
        }
        else
        {
            this.lastWrite = null;
        }

        ImGui.Separator();
        this.DrawFooter(null, snapshot);
    }

    /// <summary>
    /// While Recruitment Criteria is open for your party: picks a saved party and who of it is coming, shows the seats
    /// that gives, and writes them into the window, for the leader to check and post.
    /// </summary>
    private void DrawSavedPartySetUp(SessionSnapshot snapshot)
    {
        if (!this.partiesRequested)
        {
            this.partiesRequested = true;
            this.session.LoadParties();
        }

        ImGui.TextUnformatted("Set the seats up for a saved party");
        var status = snapshot.Parties;
        var parties = status.Usable ?? [];
        var saved = parties.FirstOrDefault(p => p.Id == this.savedPartyId);
        ImGui.SetNextItemWidth(200 * UiKit.Scale);
        using (var combo = ImRaii.Combo("##savedparty", saved?.Name ?? (status.Busy && status.Parties == null ? "Loading…" : "Pick a party")))
        {
            if (combo.Success)
            {
                foreach (var party in parties)
                {
                    using var id = ImRaii.PushId(party.Id);
                    if (ImGui.Selectable(party.Name, party.Id == this.savedPartyId))
                    {
                        this.savedPartyId = party.Id;
                        this.coming = null;
                        this.guests.Clear();
                        this.lastWrite = null;
                    }
                }
            }
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(status.Busy))
        {
            if (UiKit.IconButton("##reloadparties", FontAwesomeIcon.Redo, "Loads your saved parties from pfsear.ch again, after you change them there."))
            {
                this.session.LoadParties();
            }
        }

        ImGui.SameLine();
        if (UiKit.IconButton("##manageparties", FontAwesomeIcon.Users, "Saved parties: change who's in them and on which jobs."))
        {
            this.OpenSavedParties?.Invoke(saved?.Id);
        }

        if (status.Error != null)
        {
            UiText.Error($"Couldn't load your saved parties: {status.Error}");
        }
        else if (status.Usable is { Count: 0 })
        {
            UiText.Wrapped(UiKit.Grey, "You have no saved party with someone in it yet. Save the players you often play with in Saved parties, or join a friend's with their link.");
        }

        if (saved == null)
        {
            return;
        }

        var plan = this.partyWriter.Plan(saved, this.coming, this.guests);
        if (plan.InParty.Count > 0)
        {
            UiText.Wrapped(UiKit.Grey, "In the party: " + string.Join(", ", plan.InParty.Select(m => m.Describe())));
        }

        foreach (var member in plan.ToHold)
        {
            using var id = ImRaii.PushId($"coming{member.Id}");
            var isComing = this.coming?.Contains(member.Id) ?? true;
            if (ImGui.Checkbox(member.Name ?? string.Join("/", member.Jobs), ref isComing))
            {
                this.coming ??= plan.ToHold.Select(m => m.Id).ToHashSet();
                if (isComing)
                {
                    this.coming.Add(member.Id);
                }
                else
                {
                    this.coming.Remove(member.Id);
                }

                this.lastWrite = null;
            }

            UiKit.Tooltip($"Coming: their seat is omitted, for them to join into. Untick who isn't coming.\n"
                          + $"{member.Describe()} plays {string.Join(", then ", member.Jobs)}{(member.Position != null ? $", rather as {member.Position}" : "")}.");
            if (!isComing && UiText.AwaySeat(this.guests.Contains(member.Id)) is { } guest)
            {
                _ = guest ? this.guests.Add(member.Id) : this.guests.Remove(member.Id);
                this.lastWrite = null;
            }
        }

        foreach (var problem in plan.Problems)
        {
            UiText.Wrapped(UiKit.Orange, problem);
        }

        for (var i = 0; i < plan.Slots.Count; i++)
        {
            if (plan.Standards[i] is not { } standard)
            {
                continue;
            }

            var slot = plan.Slots[i];
            ImGui.TextDisabled(standard);
            ImGui.SameLine(36 * UiKit.Scale);
            if (slot.Kind == SlotKind.Reserved)
            {
                ImGui.TextColored(UiKit.Yellow, plan.Placement.Holds[i - (plan.Slots.Count - plan.Placement.Holds.Count)] is { Use: SeatUse.Guest } guest
                    ? $"omitted for a guest instead of {guest.Member.Describe()}" : $"omitted for {slot.Member}");
            }
            else
            {
                ImGui.TextUnformatted($"open for {PartyFinderSlotMask.DescribeCodes(slot.AcceptedJobs)}");
            }
        }

        foreach (var member in plan.Placement.Unplaced)
        {
            UiText.Wrapped(UiKit.Orange, $"No seat left takes {member.Describe()}'s jobs ({string.Join("/", member.Jobs)}).");
        }

        using (ImRaii.Disabled(!plan.CanWrite))
        {
            if (UiKit.ColoredButton("Write the seats", UiKit.PrimaryButton))
            {
                this.lastWrite = this.partyWriter.Write(saved, this.coming, this.guests);
            }
        }

        UiKit.Tooltip("Sets the window's seats as listed. Nothing is posted: check the window, then press Recruit Members yourself.");
        if (this.lastWrite is { } write)
        {
            if (write.Error != null)
            {
                UiText.Error(write.Error);
            }
            else
            {
                UiText.Wrapped(UiKit.Green, "Seats written. Check the window, then press Recruit Members.");
            }

            foreach (var warning in write.Warnings)
            {
                UiText.Warning(warning);
            }
        }
        else
        {
            ImGui.TextDisabled("Nothing is posted until you press Recruit Members.");
        }
    }

    /// <summary>Open the window, the recruitment on tenebris, its link to copy and Refresh as icons, when it was checked, and Close.</summary>
    private void DrawFooter(Recruitment? recruitment, SessionSnapshot snapshot)
    {
        if (UiKit.IconButton("##openMain", FontAwesomeIcon.WindowMaximize, "Opens the plugin's pfsear.ch window."))
        {
            this.openMainWindow();
        }

        if (recruitment != null)
        {
            ImGui.SameLine(0, 4 * UiKit.Scale);
            var url = WebsiteLinks.Recruitment(this.config.GetWebsiteUrl(), recruitment.Id);
            if (UiKit.IconButton("##browser", FontAwesomeIcon.ExternalLinkAlt, "Opens this recruitment on the pfsear.ch website:\n" + url))
            {
                Util.OpenLink(url);
            }

            ImGui.SameLine(0, 4 * UiKit.Scale);
            UiText.CopyLinkButton(url);
        }

        ImGui.SameLine(0, 4 * UiKit.Scale);
        this.panels.DrawRefreshButton();
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled(RecruitmentPanels.CheckedText(snapshot, withNext: false).Replace("checked ", ""));
        UiKit.Tooltip(RecruitmentPanels.CheckedText(snapshot, withNext: true)
                      + (this.config.BackgroundChecks ? "" : "\nAuto-refresh is off (in Settings)."));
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
