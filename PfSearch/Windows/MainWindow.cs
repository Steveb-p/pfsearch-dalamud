using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using PfSearch.Core.Api;
using PfSearch.Core.Drafting;
using PfSearch.Core.Model;
using PfSearch.Core.Reconciliation;
using PfSearch.Core.Ui;
using PfSearch.Game;
using PfSearch.Services;

namespace PfSearch.Windows;

/// <summary>
/// The open recruitment and what to do about it: what's out of date between it, the listing and the party (only while
/// something is), who's asking to join, and the slots. Settings, debugging, friends and parties have their own windows.
/// </summary>
internal sealed class MainWindow : Window
{
    private readonly Configuration config;
    private readonly Action saveConfig;
    private readonly PfSearchSession session;
    private readonly ListingTracker tracker;
    private readonly PartyFinderApplier applier;
    private readonly PartySnapshotProvider partyProvider;

    // "/pfsearch callin": open the call-in confirmation on the next draw.
    private bool callInRequested;
    private readonly RecruitmentPanels panels;
    private readonly RecruitmentPanels pickedPanels;

    // What this draw shows: the party's recruitment, or the one picked in Your recruitments.
    private PfSearchSession shown;

    public MainWindow(
        Configuration config,
        Action saveConfig,
        PfSearchSession session,
        ListingTracker tracker,
        PartyFinderApplier applier,
        PartySnapshotProvider partyProvider,
        RecruitmentPanels panels,
        RecruitmentPanels pickedPanels)
        : base("pfsear.ch###TenebrisMain")
    {
        this.config = config;
        this.saveConfig = saveConfig;
        this.session = session;
        this.shown = session;
        this.tracker = tracker;
        this.applier = applier;
        this.partyProvider = partyProvider;
        this.panels = panels;
        this.pickedPanels = pickedPanels;

        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(700, 420),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
        this.TitleBarButtons.Add(new TitleBarButton
        {
            Icon = FontAwesomeIcon.Cog,
            Click = _ => this.OpenSettings?.Invoke(),
            ShowTooltip = () => ImGui.SetTooltip("Settings"),
            IconOffset = new Vector2(2, 1),
        });
    }

    public Action? OpenSettings { get; set; }

    /// <summary>Opens the window with the saved parties, friend list and blacklist.</summary>
    public Action? OpenPeople { get; set; }

    /// <summary>Opens the list of the recruitments to pick from.</summary>
    public Action? OpenRecruitments { get; set; }

    /// <summary>Opens the history of the recruitment shown.</summary>
    public Action? OpenHistory { get; set; }

    private RecruitmentPanels Panels => this.shown == this.session ? this.panels : this.pickedPanels;

    // Room for the widest of its buttons, "Open Recruitment Criteria" with its icon.
    private static float ActionsWidth => ImGuiComponents.GetIconButtonWithTextWidth(FontAwesomeIcon.Users, PartyFinderShortcut.Label(PartyFinderShortcutKind.RecruitmentCriteria));

    public override void OnOpen()
    {
        this.session.CheckIfStale();
        if (this.config.GetConnection().IsComplete)
        {
            this.session.LoadParties();
            this.session.RecheckSupport(ApiVersions.Plugin);
        }
    }

    public override void Draw()
    {
        this.shown = this.session.Shown;
        var snapshot = this.shown.GetSnapshot();
        var configured = this.config.GetConnection().IsComplete;
        var recruitment = configured && snapshot.State == RecruitmentState.Open ? snapshot.Recruitment : null;
        this.DrawStatusStrip(snapshot, configured);
        if (configured && snapshot.Me.NeedsNewerPlugin())
        {
            UiText.Wrapped(UiKit.Orange, "This version of the plugin is too old for pfsear.ch, so parts of it won't work. Update it in the plugin installer (/xlplugins).");
        }

        ImGui.Spacing();
        if (recruitment == null)
        {
            this.callInRequested = false;
            this.DrawWithoutRecruitment(snapshot, configured);
            return;
        }

        var view = this.Panels.CurrentView(recruitment);
        var plan = this.CallInPlanFor(recruitment);
        using (var body = ImRaii.Child("##body", new Vector2(0, -this.FooterHeight(recruitment, view, snapshot)), false))
        {
            if (body.Success)
            {
                this.DrawRecruitment(recruitment, view, snapshot);
            }
        }

        this.DrawFooter(recruitment, view, plan, snapshot);
        this.DrawCallInPopup(recruitment, plan, snapshot);
        this.Panels.DrawSyncConfirmation();
    }

    // ---- Status strip and footer -----------------------------------------------------------------------------------

    /// <summary>The line at the top: whether pfsear.ch is reachable, who you are there, and when it was last checked.</summary>
    private void DrawStatusStrip(SessionSnapshot snapshot, bool configured)
    {
        using var strip = UiKit.Strip("##strip");
        if (!strip.Success)
        {
            return;
        }

        var (color, tooltip) = !configured ? (UiKit.Orange, "Not set up: paste your plugin token in Settings.")
            : snapshot.TokenRejected ? (UiKit.Red, snapshot.MeError ?? "pfsear.ch didn't accept the plugin token.")
            : snapshot.Error != null ? (UiKit.Red, snapshot.Error)
            : snapshot.MeError != null ? (UiKit.Red, snapshot.MeError)
            : this.Panels.Checked(snapshot) == CheckState.Old ? (UiKit.Orange, "Connected to pfsear.ch, but last checked a while ago.")
            : snapshot.Me != null || snapshot.LastPollAt != null ? (UiKit.Green, "Connected to pfsear.ch.")
            : (UiKit.Muted, "Not checked yet.");
        UiKit.Dot(color, tooltip);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        if (!configured)
        {
            ImGui.TextUnformatted(this.ServerName());
            ImGui.SameLine();
            ImGui.TextColored(UiKit.Orange, "not set up yet");
            return;
        }

        ImGui.TextUnformatted(snapshot.Me?.User.Describe() ?? this.ServerName());
        if (snapshot.Me != null && this.config.HasUrlOverride)
        {
            ImGui.SameLine();
            ImGui.TextColored(UiKit.Orange, "on " + this.ServerName());
        }

        UiKit.RightAligned("##checking", () =>
        {
            this.Panels.DrawChecked(snapshot);
            ImGui.SameLine();
            this.Panels.DrawRefreshButton();
            ImGui.SameLine();
            if (snapshot.Recruitments.Count > 0)
            {
                if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.List, $"Recruitments ({snapshot.Recruitments.Count})"))
                {
                    this.OpenRecruitments?.Invoke();
                }

                UiKit.Tooltip("Your open recruitments, planned ones too, to pick the one shown here.");
                ImGui.SameLine();
            }

            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Users, "Friends and parties"))
            {
                this.OpenPeople?.Invoke();
            }

            UiKit.Tooltip("Your saved parties, and your friend list and blacklist on pfsear.ch.");
        });
    }

    private string ServerName()
    {
        if (string.IsNullOrWhiteSpace(this.config.BaseUrl))
        {
            return PfSearchServer.Name;
        }

        var url = this.config.GetApiUrl();
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Authority + " (override)" : url;
    }

    /// <summary>The footer's height, so what's above leaves room for it.</summary>
    private float FooterHeight(Recruitment recruitment, ListingView? view, SessionSnapshot snapshot)
    {
        var style = ImGui.GetStyle();
        var rows = ImGui.GetFrameHeightWithSpacing();
        if (this.Panels.CloseRequested(recruitment))
        {
            var question = ImGui.CalcTextSize(RecruitmentPanels.CloseQuestion(recruitment), false, ImGui.GetContentRegionAvail().X).Y + style.ItemSpacing.Y;
            rows += question;
        }
        else if (this.FooterMessage(view, snapshot) != null)
        {
            rows += ImGui.GetTextLineHeightWithSpacing();
        }

        return rows + (style.ItemSpacing.Y * 2) + 1;
    }

    /// <summary>Call in and Close, and between them how the last one went, or that there's nothing to bring in line.</summary>
    private void DrawFooter(Recruitment recruitment, ListingView? view, CallInPlan plan, SessionSnapshot snapshot)
    {
        ImGui.Separator();
        if (this.Panels.CloseRequested(recruitment))
        {
            this.Panels.DrawCloseConfirmation(recruitment);
            return;
        }

        var (listing, pfSearch) = this.Attention(view, snapshot);
        this.DrawCallInButton(recruitment, plan, snapshot);
        if (this.session.OtherCharacter(recruitment) == null && !this.session.IsForParty(recruitment))
        {
            ImGui.SameLine();
            if (!recruitment.Live)
            {
                this.Panels.DrawStartButton(recruitment.Id, snapshot);
            }
            else
            {
                using (ImRaii.Disabled(snapshot.Acting || this.session.GetSnapshot().Acting))
                {
                    if (ImGui.Button("Use for my party"))
                    {
                        this.session.UseForParty(recruitment.Id);
                    }
                }

                UiKit.Tooltip("Your party now is for this recruitment: compare the two, and show it beside the Party Finder.");
            }
        }
        else if (view == null && !this.session.LoggedIn)
        {
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("Log in to a character to compare it with your party.");
        }
        else if (view != null && (listing || pfSearch))
        {
            // The block that says what stands below the applicants, maybe scrolled out of sight.
            ImGui.SameLine();
            UiKit.Dot(UiKit.Orange);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(UiKit.Orange, "Not in line with the party yet");
            UiKit.Tooltip("What to change is in the orange block, below the pending registrations.");
        }
        else if (view != null && this.Panels.Checked(snapshot) == CheckState.Fresh)
        {
            ImGui.SameLine();
            UiKit.Dot(UiKit.Green);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(UiKit.Grey, "Listing and pfsear.ch match the party");
        }

        const string close = "Close recruitment…";
        UiKit.RightAligned("##close", () =>
        {
            this.DrawMore(view, listing, pfSearch || (listing && view != null && OffersUpdateInstead(view, pfSearch)), snapshot);
            this.Panels.DrawCloseButton(recruitment, snapshot, close);
        });

        if (this.FooterMessage(view, snapshot) is { } message)
        {
            var line = message.Text.Split('\n')[0];
            ImGui.TextColored(message.Color, line);
            UiKit.Tooltip(line != message.Text || ImGui.GetItemRectSize().X > ImGui.GetContentRegionAvail().X ? message.Text : null);
        }
    }

    /// <summary>The latest outcome of a footer button: a failed close, a call-in, or an apply or update that failed though nothing looks out of date.</summary>
    private (string Text, Vector4 Color)? FooterMessage(ListingView? view, SessionSnapshot snapshot)
    {
        if (!snapshot.Close.Busy && snapshot.Close is { Failed: true, Message: { } closeError })
        {
            return (closeError, UiKit.Red);
        }

        if (snapshot.Recruitment is { Live: false } shown && snapshot.Start.ErrorFor(shown.Id) is { } startError)
        {
            return (startError, UiKit.Red);
        }

        var (listing, pfSearch) = this.Attention(view, snapshot);
        if (!listing && this.applier.State is (ApplyState.Failed or ApplyState.NeedsLeader))
        {
            return (this.applier.Status, this.applier.State == ApplyState.Failed ? UiKit.Red : UiKit.Orange);
        }

        if (!pfSearch && this.Panels.SyncFailed(snapshot) && this.Panels.SyncStatus(snapshot) is { } sync)
        {
            return sync;
        }

        if (snapshot.CallIn is { Busy: false, Message: { } callIn })
        {
            return (callIn, snapshot.CallIn.Failed ? UiKit.Red : UiKit.Green);
        }

        return snapshot.Error != null ? (snapshot.Error, UiKit.Red) : null;
    }

    /// <summary>A menu with Apply and Update for when they aren't shown above, as nothing looks out of date.</summary>
    private void DrawMore(ListingView? view, bool listing, bool pfSearch, SessionSnapshot snapshot)
    {
        var apply = view is { IsOwner: true } && !listing;
        if (view == null || (!apply && pfSearch))
        {
            return;
        }

        if (UiKit.IconButton("##more", FontAwesomeIcon.EllipsisH, "Apply to Party Finder or update pfsear.ch, though nothing looks out of date."))
        {
            ImGui.OpenPopup("##moreMenu");
        }

        ImGui.SameLine();
        using var popup = ImRaii.Popup("##moreMenu");
        if (!popup.Success)
        {
            return;
        }

        if (apply && ImGui.Selectable("Apply to Party Finder again"))
        {
            this.applier.Start();
        }

        if (!pfSearch)
        {
            this.Panels.DrawSyncMenuItem(snapshot, "Update pfsear.ch from the game");
        }
    }

    // ---- What needs attention ---------------------------------------------------------------------------------------

    /// <summary>Whether the listing, and pfsear.ch, have something to show: out of date, being brought in line, or failed at it.</summary>
    private (bool Listing, bool PfSearch) Attention(ListingView? view, SessionSnapshot snapshot)
        => view == null ? (false, false)
            : (!view.ListingMatches || this.applier.IsBusy,
                !view.PfSearchUpToDate || PartyWarnings(view).Any() || snapshot.Sync.Busy);

    /// <summary>What's out of date, each with the button that fixes it. Nothing at all while everything matches.</summary>
    private void DrawAttention(Recruitment recruitment, ListingView view, SessionSnapshot snapshot)
    {
        var (listing, pfSearch) = this.Attention(view, snapshot);
        if (!listing && !pfSearch)
        {
            return;
        }

        AttentionTable(() => this.DrawAttentionRows(recruitment, view, snapshot, listing, pfSearch));
    }

    private static void AttentionTable(Action rows)
    {
        ImGui.Spacing();
        using var border = ImRaii.PushColor(ImGuiCol.TableBorderStrong, UiKit.Orange with { W = 0.35f })
            .Push(ImGuiCol.TableBorderLight, UiKit.Orange with { W = 0.2f });
        using var padding = ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(8, 6) * UiKit.Scale);
        using var table = ImRaii.Table("##attention", 2, ImGuiTableFlags.BordersOuter | ImGuiTableFlags.BordersInnerH);
        if (!table.Success)
        {
            return;
        }

        ImGui.TableSetupColumn("##what", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("##actions", ImGuiTableColumnFlags.WidthFixed, ActionsWidth);
        rows();
    }

    private void DrawAttentionRows(Recruitment recruitment, ListingView view, SessionSnapshot snapshot, bool listing, bool pfSearch)
    {
        if (listing)
        {
            AttentionRow();
            this.DrawListingComparison(view);
            this.Panels.DrawApplyStatus();
            ImGui.TableNextColumn();
            if (view.IsOwner || this.applier.IsBusy)
            {
                this.Panels.DrawApplyButton(recruitment, view);
            }

            if (OffersUpdateInstead(view, pfSearch) && !this.applier.IsBusy)
            {
                this.Panels.DrawSyncButton(snapshot, "Update pfsear.ch instead", primary: true);
            }

            this.Panels.DrawOpenPartyFinder();
        }

        if (pfSearch)
        {
            AttentionRow();
            this.Panels.DrawFreshness(view, snapshot);
            this.Panels.DrawWithoutSlot(view);
            foreach (var warning in PartyWarnings(view))
            {
                UiText.Warning(warning);
            }

            this.Panels.DrawSyncOutcome(snapshot);
            ImGui.TableNextColumn();
            this.Panels.DrawSyncButton(snapshot, "Update pfsear.ch", primary: true);
        }
    }

    /// <summary>Which of the two is right only the leader knows, so changing the recruitment is offered beside changing the listing.</summary>
    private static bool OffersUpdateInstead(ListingView view, bool pfSearch) => !pfSearch && (view.ListingActive || !view.IsOwner);

    private static void AttentionRow()
    {
        ImGui.TableNextRow();
        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(UiKit.Orange with { W = 0.08f }));
        ImGui.TableNextColumn();
    }

    private static IEnumerable<string> PartyWarnings(ListingView view)
    {
        foreach (var warning in view.Result.Warnings.Concat(view.Result.SyncHints))
        {
            yield return warning;
        }

        if (view.Result.OutsideRoster.Count > 0)
        {
            var names = view.Result.OutsideRoster.Select(m => m.NameWithWorld).ToList();
            yield return $"{string.Join(", ", names)} {(names.Count == 1 ? "is" : "are")} in the party without a pfsear.ch slot.";
        }
    }

    /// <summary>How the party's listing compares with the recruitment: the owner's to change, or a member's to pass on.</summary>
    private void DrawListingComparison(ListingView view)
    {
        if (view.IsOwner && !view.ListingActive)
        {
            ImGui.TextColored(UiKit.Orange, "No listing up. Posting puts one up with:");
            Bullets(view.Changes);
            return;
        }

        if (view.Comparison is not { Compared: true } comparison)
        {
            UiText.Wrapped(UiKit.Yellow, view.Comparison?.Problem ?? "Your listing couldn't be compared.");
            if (view.PrivacyChange is { } privacy)
            {
                Bullets([privacy]);
            }

            return;
        }

        if (view.ListingMatches)
        {
            ImGui.TextUnformatted("The listing matches the recruitment");
            return;
        }

        UiText.Wrapped(UiKit.Orange, view.IsOwner ? "Your listing differs from the recruitment" : "The listing differs from the recruitment");
        UiKit.Tooltip(view.Source != null ? "Compared with " + view.Source + "." : null);
        if (view.IsOwner && view.CriteriaWindowOpen)
        {
            UiText.Wrapped(UiKit.Grey, "Compared with what's in Recruitment Criteria, which isn't posted until you press Recruit Members.");
        }
        else if (!view.IsOwner)
        {
            UiText.Wrapped(UiKit.Grey, $"Only {view.Party.PartyLeader()?.NameWithWorld ?? "the party leader"} can change it.");
        }

        Bullets(view.Changes);
        if (comparison.ExpectedOmitted != comparison.ActualOmitted)
        {
            ImGui.TextDisabled($"Omitted seats: {comparison.ActualOmitted} in the listing, {comparison.ExpectedOmitted} needed.");
        }
    }

    private static void Bullets(IEnumerable<PendingChange> changes)
    {
        foreach (var change in changes)
        {
            ImGui.TextWrapped("• " + change.Description);
        }
    }

    // ---- Call in ---------------------------------------------------------------------------------------------------

    /// <summary>Opens the window's call-in confirmation (for <c>/pfsear.ch callin</c>). Nothing is sent until it's confirmed.</summary>
    public void RequestCallIn()
    {
        this.session.ShowPartys();
        this.callInRequested = true;
        this.session.ResetCallInStatus();
    }

    private CallInPlan CallInPlanFor(Recruitment recruitment)
    {
        var party = this.partyProvider.Capture();
        return CallInPlan.For(recruitment, party.IsLoggedIn ? party.Members : []);
    }

    /// <summary>"Call in": lists who pfsear.ch would message, and only calls them in once confirmed.</summary>
    private void DrawCallInButton(Recruitment recruitment, CallInPlan plan, SessionSnapshot snapshot)
    {
        var closed = recruitment.IsClosedAt(DateTimeOffset.UtcNow);
        var busy = snapshot.CallIn.Busy;
        using (ImRaii.Disabled(!plan.HasAnyone || busy || closed))
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Bullhorn, busy ? "Calling in…" : $"Call in ({plan.ToCall.Count})"))
            {
                this.callInRequested = true;
                this.shown.ResetCallInStatus();
            }
        }

        UiKit.Tooltip((closed ? "The recruitment is closed."
                          : plan.HasAnyone ? "pfsear.ch messages each accepted member who isn't in the party yet (a Discord DM) that they can join now, with the password. You'll see who first."
                          : "Nobody to call in: every accepted member is in the party, as pfsear.ch knows from the last sync.")
                      + (recruitment.CalledInAt is { } calledInAt ? $"\nLast called in {FormatAgo(calledInAt)}." : ""));
    }

    private void DrawCallInPopup(Recruitment recruitment, CallInPlan plan, SessionSnapshot snapshot)
    {
        const string popupId = "Call everyone in?###tenebrisCallIn";
        if (this.callInRequested)
        {
            this.callInRequested = false;
            ImGui.OpenPopup(popupId);
        }

        var open = true;
        if (!ImGui.BeginPopupModal(popupId, ref open, ImGuiWindowFlags.AlwaysAutoResize))
        {
            return;
        }

        this.DrawCallInConfirmation(recruitment, plan, recruitment.IsClosedAt(DateTimeOffset.UtcNow) || snapshot.CallIn.Busy);
        ImGui.EndPopup();
    }

    private void DrawCallInConfirmation(Recruitment recruitment, CallInPlan plan, bool disabled)
    {
        if (!plan.HasAnyone)
        {
            ImGui.TextUnformatted("Nobody to call in: every accepted member is in the party, as pfsear.ch knows from the last sync.");
        }
        else
        {
            ImGui.TextUnformatted($"For \"{recruitment.Title}\"{(recruitment.EarliestStart is { } start && start > DateTimeOffset.UtcNow ? $", which starts {PlannedDuration.After($"{start.ToLocalTime():ddd d MMM HH:mm}", recruitment.Duration)}" : "")}.");
            ImGui.TextUnformatted(recruitment.Password is { } password
                ? $"pfsear.ch will message these accepted members (a Discord DM, if they allow it) that they can join now, with the password {password}:"
                : "pfsear.ch will message these accepted members (a Discord DM, if they allow it) that they can join now. There's no password to send:");
            foreach (var registration in plan.ToCall)
            {
                ImGui.BulletText($"{registration.Character.NameWithWorld} ({registration.Job}" +
                                 (recruitment.GetSlot(registration.Position)?.Label is { } label ? $", {label})" : ")"));
            }

            if (this.tracker.Current is { PfSearchUpToDate: false, Freshness: { } freshness } && this.tracker.Current.Recruitment.Id == recruitment.Id)
            {
                Warning($"pfsear.ch is out of date with the party ({freshness.Changes.Count} change(s)): update pfsear.ch from the game first, so it calls in the right people.");
            }

            if (plan.InPartyNow.Count > 0)
            {
                Warning($"{string.Join(", ", plan.InPartyNow.Select(r => r.Character.NameWithWorld))} {(plan.InPartyNow.Count == 1 ? "is" : "are")} in your party now, "
                        + "but pfsear.ch hasn't seen it yet, so they'd be called too. Update pfsear.ch from the game first to leave them out.");
            }

            if (this.tracker.Current is { IsOwner: true } view && view.Recruitment.Id == recruitment.Id)
            {
                if (!view.ListingActive)
                {
                    Warning("Your Party Finder listing isn't up yet.");
                }
                else if (view.PrivacyChange is { } privacy)
                {
                    Warning(privacy.Description + ".");
                }
            }
        }

        ImGui.Spacing();
        using (ImRaii.Disabled(!plan.HasAnyone || disabled))
        {
            if (UiKit.ColoredButton("Call them in", UiKit.PrimaryButton))
            {
                this.shown.CallIn();
                ImGui.CloseCurrentPopup();
            }
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            ImGui.CloseCurrentPopup();
        }
    }

    // ---- The recruitment --------------------------------------------------------------------------------------------

    private void DrawWithoutRecruitment(SessionSnapshot snapshot, bool configured)
    {
        if (!configured)
        {
            ImGui.TextDisabled(string.IsNullOrWhiteSpace(this.config.Token)
                ? "Paste your plugin token in Settings first."
                : "The API URL override in the debug window isn't a valid http(s) URL.");
            if (ImGui.Button("Open Settings"))
            {
                this.OpenSettings?.Invoke();
            }

            this.Panels.DrawTokenLink(snapshot);
            return;
        }

        if (snapshot.Error != null)
        {
            UiText.Error(snapshot.Error);
        }

        if (snapshot.State == RecruitmentState.Unknown)
        {
            ImGui.TextDisabled(snapshot.Error != null ? "Couldn't check pfsear.ch yet."
                : this.session.LoggedIn ? "Checking pfsear.ch…" : "Log in to a character to check pfsear.ch.");
            return;
        }

        this.DrawNoRecruitment(snapshot);
    }

    private void DrawRecruitment(Recruitment recruitment, ListingView? view, SessionSnapshot snapshot)
    {
        this.DrawRecruitmentHeader(recruitment, view, snapshot);
        if (view == null && this.session.OtherCharacter(recruitment) is { } characters)
        {
            AttentionTable(() =>
            {
                AttentionRow();
                RecruitmentPanels.DrawOtherCharacter(recruitment, characters);
                ImGui.TableNextColumn();
                this.Panels.DrawOpenForCharacter(characters.Current);
            });
        }

        if (recruitment.AskingParty)
        {
            this.Panels.DrawAsking(recruitment, snapshot);
        }

        var pending = recruitment.Registrations.Count(r => r.IsPending);
        // Nobody can register while the party is asked first.
        if (!recruitment.AskingParty || pending > 0)
        {
            this.DrawPending(recruitment, pending, snapshot);
        }

        // Below the applicants: it comes and goes with the party, and would move their buttons under the pointer.
        if (view != null)
        {
            this.DrawAttention(recruitment, view, snapshot);
        }

        UiKit.SectionStart("Party");
        ImGui.SameLine();
        this.Panels.DrawSlotCounts(recruitment);
        if (view != null)
        {
            UiKit.RightAligned("##partyChanges", () => this.Panels.DrawPartyChangesToggle(RecruitmentPanels.PartyChangesLabel));
        }
        else
        {
            UiKit.SectionEnd();
        }

        this.Panels.DrawSlotsTable(recruitment, snapshot);
    }

    private void DrawPending(Recruitment recruitment, int pending, SessionSnapshot snapshot)
    {
        UiKit.SectionStart("Pending registrations");
        ImGui.SameLine();
        UiKit.Chip(pending.ToString(), pending > 0 ? UiKit.Violet : UiKit.Grey);
        if (!this.Panels.DrawAutoRefreshOff(recruitment))
        {
            UiKit.SectionEnd();
        }

        this.Panels.DrawRegistrations(recruitment, snapshot);
    }

    /// <summary>The title and its status, when and where, who leads (when it isn't only you), and the password. The notes are on hover.</summary>
    private void DrawRecruitmentHeader(Recruitment recruitment, ListingView? view, SessionSnapshot snapshot)
    {
        var closed = recruitment.IsClosedAt(DateTimeOffset.UtcNow);
        this.Panels.DrawTitle(recruitment.Title);
        ImGui.SameLine();
        var (status, color) = closed ? ("Closed", UiKit.Red) : recruitment.Full ? ("Full", UiKit.Green) : ("Open", UiKit.Green);
        UiKit.Chip(status, color);
        if (!closed && !recruitment.Live)
        {
            ImGui.SameLine(0, 4 * UiKit.Scale);
            if (recruitment.IsWaitingToStart(DateTimeOffset.UtcNow))
            {
                UiKit.Chip("Waiting to start", UiKit.Orange, "Its start has come. Start it below once your party is up in the game.");
            }
            else
            {
                UiKit.Chip("Planned", UiKit.Grey, "Its party isn't up in the game yet.");
            }
        }

        if (recruitment.IsCoLeader)
        {
            ImGui.SameLine(0, 4 * UiKit.Scale);
            UiKit.Chip("You co-lead this", UiKit.Violet);
        }

        UiKit.RightAligned("##browser", () =>
        {
            if (UiKit.IconButton("##history", FontAwesomeIcon.History, "History: who did what in this recruitment"))
            {
                this.OpenHistory?.Invoke();
            }

            ImGui.SameLine(0, 4 * UiKit.Scale);
            UiText.RecruitmentLinkButtons(WebsiteLinks.Recruitment(this.config.GetWebsiteUrl(), recruitment.Id));
        });

        var details = new List<string>();
        if (recruitment.Duty != null)
        {
            details.Add(recruitment.Duty.Name);
        }

        if (recruitment.EarliestStart is { } earliest)
        {
            details.Add(PlannedDuration.After($"{(recruitment.Live ? "won't start before" : "planned for")} {earliest.ToLocalTime():ddd d MMM HH:mm}", recruitment.Duration));
        }
        else if (PlannedDuration.About(recruitment.Duration) is { } about)
        {
            details.Add(about);
        }

        details.Add($"closes by itself {recruitment.ClosesAt.ToLocalTime():ddd d MMM HH:mm}");
        UiText.Wrapped(UiKit.Grey, string.Join(" · ", details));
        UiKit.Tooltip($"Opened {recruitment.OpenedAt.ToLocalTime():ddd d MMM HH:mm}"
                      + (string.IsNullOrWhiteSpace(recruitment.Notes) ? "" : "\n\n" + recruitment.Notes));

        if (recruitment.IsCoLeader || recruitment.CoLeaders.Count > 0 || !recruitment.Leader.IsOnPfSearch)
        {
            DrawLeaders(recruitment);
        }

        if (this.Panels.OpenFromListingError is { } error)
        {
            UiText.Error(error);
        }

        this.Panels.DrawPassword(recruitment, snapshot, compact: false);
        // An error after the password can be long: it would push this out of the window.
        if (!snapshot.Password.Failed)
        {
            ImGui.SameLine(0, 16 * UiKit.Scale);
        }

        this.Panels.DrawAudience(recruitment, snapshot);
        if (snapshot.Create is { Succeeded: true, Error: { } warning } && snapshot.Create.RecruitmentId == recruitment.Id && recruitment.Audience is not { Private: true })
        {
            UiText.Error(warning);
        }
    }

    private static void DrawLeaders(Recruitment recruitment)
    {
        ImGui.TextUnformatted($"Led by {recruitment.Leader.Character.NameWithWorld}");
        if (!recruitment.Leader.IsOnPfSearch)
        {
            ImGui.SameLine();
            ImGui.TextDisabled("· not on pfsear.ch");
        }

        if (recruitment.CoLeaders.Count > 0)
        {
            ImGui.SameLine();
            ImGui.TextDisabled($"· co-leader{(recruitment.CoLeaders.Count == 1 ? "" : "s")} " + string.Join(", ", recruitment.CoLeaders.Select(u => u.Describe())));
        }
    }

    /// <summary>With no recruitment open: a way to open one, from the listing or on the website.</summary>
    private void DrawNoRecruitment(SessionSnapshot snapshot)
    {
        this.Panels.DrawClosed(snapshot);
        var source = this.Panels.DraftSource();
        var line = ImGui.GetTextLineHeightWithSpacing();
        var block = (line * 1.4f) + (line * 2) + ImGui.GetFrameHeightWithSpacing() + line + (ImGui.GetStyle().ItemSpacing.Y * 4);
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + MathF.Max(0, (ImGui.GetContentRegionAvail().Y - block) / 2));

        const string title = "No open recruitment";
        UiKit.Center(this.Panels.TitleWidth(title));
        this.Panels.DrawTitle(title);

        ImGui.Spacing();
        var width = MathF.Min(440 * UiKit.Scale, ImGui.GetContentRegionAvail().X);
        UiKit.Center(width);
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
        UiText.Wrapped(UiKit.Grey, "Put your Party Finder listing up, then open a recruitment for it on pfsear.ch. "
                                   + "The plugin can draft one from the listing for you to check first.");
        ImGui.PopTextWrapPos();

        ImGui.Spacing();
        const string fromListing = "Open from my listing";
        const string onWebsite = "Open on pfsear.ch";
        var withWebsite = source.Kind == SyncSourceKind.None;
        UiKit.Center(UiKit.ButtonWidth(fromListing) + (withWebsite
            ? ImGui.GetStyle().ItemSpacing.X + UiKit.IconButtonWidth(FontAwesomeIcon.ExternalLinkAlt)
              + ImGui.CalcTextSize(onWebsite).X + ImGui.GetStyle().ItemInnerSpacing.X
            : 0));
        this.Panels.DrawOpenFromListing(source, primary: true);
        if (withWebsite)
        {
            ImGui.SameLine();
            this.Panels.DrawOpenOnWebsite(onWebsite);
        }

        UiKit.Center(MathF.Min(ImGui.CalcTextSize(source.Reason).X, ImGui.GetContentRegionAvail().X));
        UiText.Wrapped(source.Kind == SyncSourceKind.None ? UiKit.Orange : UiKit.Grey, source.Reason);
        if (this.Panels.OpenFromListingError is { } error)
        {
            UiText.Error(error);
        }
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------------

    private static void Warning(string message) => UiText.Warning(message);

    private static string FormatAgo(DateTimeOffset at) => UiText.Ago(at);
}
